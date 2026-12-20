// Handler for translating configured PlayMakerArrayListProxy data sources.
// Used for HUD, magazine, and other known array-backed content.

using UnityEngine;
using System.Collections.Generic;
using System.Collections;

namespace MWC_Localization_Core
{
    public class ArrayListProxyHandler : ITranslationSurface
    {
        private const string MagazineCoverPath = "Systems/MarkettiMagazine";

        public string Name { get { return "ArrayListProxyHandler"; } }
        public SurfaceCadence Cadence { get { return SurfaceCadence.Slow; } }
        public bool IsComplete { get { return IsArrayMonitoringComplete && IsFontMonitoringComplete; } }
        public bool IsArrayMonitoringComplete { get { return translatedArrays.Count >= arrayPaths.Count; } }
        public bool IsFontMonitoringComplete
        {
            get { return parentSearchPaths != null && completedParentPaths.Count >= parentSearchPaths.Count; }
        }

        // Reference to main translation dictionary (from Plugin)
        private TranslationDictionary mainTranslations;
        private TextMeshTranslator translator;
        
        // Config: List of array paths to translate (path:index)
        // Example: "GUI/HUD/Day/HUDValue:0"
        private HashSet<string> arrayPaths = new HashSet<string>();
        
        // Track which arrays we've already translated
        private HashSet<string> translatedArrays = new HashSet<string>();
        
        // Track which TextMesh instances already have fonts applied (by instance ID)
        private HashSet<int> fontAppliedInstances = new HashSet<int>();
        
        // Track parent paths whose current TextMeshes no longer need a new font application.
        private HashSet<string> completedParentPaths = new HashSet<string>();
        
        // Parent paths to search for TextMesh components (for performance)
        // Apply fonts to all TextMeshes under these paths.
        private List<string> parentSearchPaths;
        
        // Cache for array proxies to avoid repeated lookups
        private Dictionary<string, PlayMakerArrayListProxy> arrayProxyCache 
            = new Dictionary<string, PlayMakerArrayListProxy>();

        public void Initialize(TranslationContext ctx)
        {
            mainTranslations = ctx.Translations;
            translator = ctx.Translator;
            InitializeArrayPaths();
        }

        public int InitialPass()
        {
            if (IsComplete) return 0;
            int total = TranslateAllArrays();
            ApplyFontsToArrayElements();
            return total;
        }

        public int MonitorTick(float deltaTime)
        {
            int total = IsArrayMonitoringComplete ? 0 : MonitorAndTranslateArrays();
            ApplyFontsToArrayElements();
            return total;
        }

        public void InitializeArrayPaths()
        {
            // Hardcoded array paths discovered from game data
            // Format: "GameObject/Path:ComponentIndex"
            arrayPaths.Clear();
            
            // HUD Elements
            arrayPaths.Add("GUI/HUD/Day/HUDValue:0");  // Day names: MONDAY, TUESDAY, etc.
            
            // Magazine System
            // Logic / Set issue nmbr reads Days into DayS before rendering the cover.
            arrayPaths.Add(MagazineCoverPath + ":7");
            arrayPaths.Add("CARPARTS/PARTSYSTEM/PostSystem/KeywordsFI:0"); // LinesSelected (FI)
            arrayPaths.Add("CARPARTS/PARTSYSTEM/PostSystem/KeywordsFI:1"); // LinesRandom1 (FI)
            arrayPaths.Add("CARPARTS/PARTSYSTEM/PostSystem/KeywordsFI:2"); // LinesRandom2 (FI)
            arrayPaths.Add("CARPARTS/PARTSYSTEM/PostSystem/KeywordsEN:0"); // LinesSelected (EN)
            arrayPaths.Add("CARPARTS/PARTSYSTEM/PostSystem/KeywordsEN:1"); // LinesRandom1 (EN)
            arrayPaths.Add("CARPARTS/PARTSYSTEM/PostSystem/KeywordsEN:2"); // LinesRandom2 (EN)
            arrayPaths.Add("CARPARTS/PARTSYSTEM/PostSystem/VINLIST_TirePics:1"); // Tire picture descriptions (FI)
            arrayPaths.Add("CARPARTS/PARTSYSTEM/PostSystem/VINLIST_TirePics:2"); // Tire picture descriptions (EN)

            // Bank Account
            arrayPaths.Add("Systems/BankAccount:0"); // Selite : Transaction descriptions (FI)

            // Auction item names (the bid amount is appended separately by the FSM).
            arrayPaths.Add("JOBS/AUCTION/AuctionDB:1"); // Items

            // Day Array
            arrayPaths.Add("Systems/TV/TVGraphics/CHAT/Day:0");
            arrayPaths.Add("Systems/TV/TVGraphics/GFXTanaanWeek/Text:0");
            arrayPaths.Add("Systems/TV/TVGraphics/GFXTanaanSat1/Text:0");
            arrayPaths.Add("Systems/TV/TVGraphics/GFXTanaanSun1/Text:0");
            arrayPaths.Add("Systems/TV/TVGraphics/GFXTanaanSat2/Text:0");
            arrayPaths.Add("Systems/TV/TVGraphics/GFXTanaanSun2/Text:0");

            // Initialize TextMesh display path mappings
            InitializeTextMeshMappings();
        }

        private void InitializeTextMeshMappings()
        {
            // Parent paths to search under - apply fonts to all TextMeshes under these paths
            // Paths are specific enough that all children should get the localized font mapping
            parentSearchPaths = new List<string>
            {
                "GUI/HUD/Day",                            // HUD Day Display
                "Sheets/YellowPagesMagazine/Pages",       // Both pages, including inactive columns
            };
        }

        public void ClearTranslations()
        {
            // All translation data belongs to the shared dictionary.
        }

        public void Reset()
        {
            translatedArrays.Clear();
            arrayProxyCache.Clear();
            fontAppliedInstances.Clear();
            completedParentPaths.Clear();
        }

        // Translate configured arrays during scene initialization.
        public int TranslateAllArrays()
        {
            int totalTranslated = 0;

            foreach (string arrayKey in arrayPaths)
            {
                // Skip if already translated
                if (translatedArrays.Contains(arrayKey))
                    continue;

                int translated = TranslateArray(arrayKey);
                if (translated > 0)
                {
                    totalTranslated += translated;
                    translatedArrays.Add(arrayKey);
                }
            }

            return totalTranslated;
        }

        // Translate a specific array by path:index key
        private int TranslateArray(string arrayKey)
        {
            // Parse arrayKey: "GameObject/Path:ComponentIndex"
            int colonIndex = arrayKey.LastIndexOf(':');
            if (colonIndex <= 0)
            {
                CoreConsole.Warning($"Formato de chave de array inválido (esperado 'path:index'): {arrayKey}");
                return 0;
            }

            string lookupPath = arrayKey.Substring(0, colonIndex);

            PlayMakerArrayListProxy proxy;
            if (!arrayProxyCache.TryGetValue(arrayKey, out proxy) || proxy == null)
            {
                int componentIndex;
                if (!int.TryParse(arrayKey.Substring(colonIndex + 1), out componentIndex))
                {
                    CoreConsole.Warning($"Índice de componente inválido na chave de array: {arrayKey}");
                    return 0;
                }

                proxy = FindProxy(lookupPath, componentIndex);
                if (proxy == null)
                    return 0;

                arrayProxyCache[arrayKey] = proxy;
            }

            // Translate array contents using existing translation dictionaries
            int translatedCount = 0;

            // Translate the serialized prefill list first. It exists even while the
            // GameObject is inactive, so when PlayMaker prefills the runtime arrayList
            // on activation it copies already-translated strings instead of the
            // original text - removing the visible original-then-translated flip.
            translatedCount += TranslatePreFillStringList(proxy, lookupPath);

            ArrayList arrayList = proxy.arrayList;

            // Inactive objects' proxies may not have populated arrayList yet - retry next tick.
            if (arrayList == null)
                return translatedCount;

            for (int i = 0; i < arrayList.Count; i++)
            {
                if (arrayList[i] == null)
                    continue;

                string original = arrayList[i].ToString();
                if (string.IsNullOrEmpty(original))
                    continue;

                string translation = FindTranslation(original, lookupPath);
                if (translation != null)
                {
                    arrayList[i] = translation;
                    translatedCount++;
                }
            }

            if (translatedCount > 0)
            {
                CoreConsole.Print($"[ArrayListProxyHandler] Traduziu {translatedCount}/{arrayList.Count} itens em {arrayKey}");
            }

            return translatedCount;
        }

        private static PlayMakerArrayListProxy FindProxy(string path, int index)
        {
            // Each schedule has two children named Text. Only one owns the Days list.
            if (path.StartsWith("Systems/TV/TVGraphics/GFXTanaan", System.StringComparison.Ordinal))
            {
                GameObject schedule = LocalizationUtils.FindGameObjectIncludingInactive(path.Substring(0, path.LastIndexOf('/')));
                if (schedule == null) return null;
                foreach (var candidate in schedule.GetComponentsInChildren<PlayMakerArrayListProxy>(true))
                    if (candidate != null && candidate.referenceName == "Days"
                        && LocalizationUtils.GetGameObjectPath(candidate.gameObject) == path)
                        return candidate;
                return null;
            }

            GameObject obj = LocalizationUtils.FindGameObjectIncludingInactive(path);
            if (obj == null) return null;
            var proxies = obj.GetComponents<PlayMakerArrayListProxy>();
            if (path == MagazineCoverPath)
            {
                // The other lists contain artwork and saved layout data.
                foreach (var candidate in proxies)
                    if (candidate != null && candidate.referenceName == "Days")
                        return candidate;
                return null;
            }
            return index >= 0 && index < proxies.Length ? proxies[index] : null;
        }

        // Retry only pending targets. Inactive proxies copy the serialized strings
        // in Awake, so a populated string prefill is sufficient even on an F8 reload.
        public int MonitorAndTranslateArrays()
        {
            int total = TranslateAllArrays();
            foreach (var pair in arrayProxyCache)
            {
                if (translatedArrays.Contains(pair.Key)) continue;
                var proxy = pair.Value;
                if (proxy == null) continue;

                bool ready = proxy.arrayList != null
                    ? proxy.arrayList.Count > 0
                    : proxy.preFillType == PlayMakerCollectionProxy.VariableEnum.String
                        && proxy.preFillStringList != null && proxy.preFillStringList.Count > 0;
                if (ready) translatedArrays.Add(pair.Key);
            }
            return total;
        }

        // Translate a proxy's serialized prefill list in place. Returns count translated.
        private int TranslatePreFillStringList(PlayMakerArrayListProxy proxy, string lookupPath)
        {
            List<string> preFill = proxy.preFillStringList;
            if (preFill == null || preFill.Count == 0)
                return 0;

            int translatedCount = 0;
            for (int i = 0; i < preFill.Count; i++)
            {
                string original = preFill[i];
                if (string.IsNullOrEmpty(original))
                    continue;

                string translation = FindTranslation(original, lookupPath);
                if (translation != null)
                {
                    preFill[i] = translation;
                    translatedCount++;
                }
            }

            return translatedCount;
        }

        // Find translation from the shared dictionary. lookupPath is the proxy's
        // GameObject path (without the :index suffix); it's used to resolve
        // path-scoped entries (e.g. translate_magazine.txt restricted to
        // CARPARTS/PARTSYSTEM/PostSystem/*).
        private string FindTranslation(string original, string lookupPath)
        {
            if (mainTranslations.TryGetExact(original, lookupPath, out string translation))
                return lookupPath == MagazineCoverPath ? translation.ToUpperInvariant() : translation;

            return null;
        }

        // Apply localized fonts to TextMesh components displaying array data
        // Call this once during scene initialization, then periodically until all paths are complete
        public int ApplyFontsToArrayElements()
        {
            if (translator == null)
                return 0;

            // Early exit if all parent paths have been fully processed
            if (completedParentPaths.Count >= parentSearchPaths.Count)
                return 0;

            int fontsApplied = 0;

            // Search only under known parent paths to avoid a scene-wide lookup.
            foreach (string parentPath in parentSearchPaths)
            {
                // Skip already completed parent paths (huge performance boost)
                if (completedParentPaths.Contains(parentPath))
                    continue;

                GameObject parent = LocalizationUtils.FindGameObjectIncludingInactive(parentPath);
                if (parent == null)
                    continue; // Not loaded yet - will try again later

                // Get all TextMesh components under this parent and apply fonts to ALL of them
                TextMesh[] textMeshes = parent.GetComponentsInChildren<TextMesh>(true);
                
                bool anyNewFonts = false;

                foreach (TextMesh textMesh in textMeshes)
                {
                    if (textMesh == null)
                        continue;

                    // Skip if already processed this instance
                    int instanceId = textMesh.GetInstanceID();
                    if (fontAppliedInstances.Contains(instanceId))
                        continue;

                    string textMeshPath = LocalizationUtils.GetGameObjectPath(textMesh.gameObject);

                    // Apply font to this TextMesh
                    if (translator.ApplyFontOnly(textMesh, textMeshPath))
                    {
                        fontsApplied++;
                        fontAppliedInstances.Add(instanceId);
                        anyNewFonts = true;
                    }
                }

                // Only mark this parent path as complete if we actually found TextMeshes under it
                // and none of them produced a new font application. If textMeshes.Length == 0 the
                // parent exists but children haven't been lazy-loaded yet - retry on the next tick.
                if (textMeshes.Length > 0 && !anyNewFonts)
                {
                    completedParentPaths.Add(parentPath);
                }
            }

            if (fontsApplied > 0)
            {
                CoreConsole.Print($"[ArrayListProxyHandler] Aplicou fonte Custom em {fontsApplied} componentes TextMesh ({completedParentPaths.Count}/{parentSearchPaths.Count} caminhos concluídos)");
            }

            return fontsApplied;
        }
    }
}
