using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using UnityEngine;

namespace MSC_Localization_Core
{
    /// <summary>
    /// Applies hardcoded PlayMaker FSM source translations through loaded translation data.
    /// The registration table itself lives in <c>FsmTextHook.BuiltInTargets.cs</c>.
    /// </summary>
    public partial class FsmTextHook : ITranslationSurface
    {
        public string Name { get { return "FsmTextHook"; } }
        public SurfaceCadence Cadence { get { return SurfaceCadence.OncePerScene; } }
        public bool IsComplete { get { return false; } }

        public int InitialPass()
        {
            UpdateForCurrentScene();
            return 0;
        }

        public bool ApplyForScene(string sceneName)
        {
            return UpdateForScene(sceneName);
        }

        public int MonitorTick(float deltaTime)
        {
            return 0;
        }

        public void Reset()
        {
            ResetRuntimeState();
        }

        public void ClearTranslations()
        {
            // All translation data belongs to the shared dictionary.
        }

        private readonly List<FsmTarget> targets = new List<FsmTarget>();
        private TranslationDictionary translations;
        private readonly Dictionary<string, string> translationCache = new Dictionary<string, string>();
        private readonly Dictionary<string, string> buildStringCache = new Dictionary<string, string>();
        private readonly HashSet<string> resolvedTargets = new HashSet<string>();
        private readonly HashSet<string> warnedTargets = new HashSet<string>();
        private readonly HashSet<int> initializedFsmIds = new HashSet<int>();

        private sealed class FsmRule
        {
            public readonly string Source;
            public readonly string Translation;

            public FsmRule(string source, string translation)
            {
                Source = source;
                Translation = translation;
            }
        }

        private sealed class FsmTarget
        {
            public readonly string Key;
            public readonly string ObjectPath;
            public readonly string FsmName;
            public readonly string StateName;
            public readonly int ActionIndex;
            public readonly bool WholeFsm;
            public readonly List<FsmRule> Rules = new List<FsmRule>();
            // Only targets with derived fragments need a separate rule set.
            public List<FsmRule> BuildRules;

            public FsmTarget(string objectPath, string fsmName, string stateName, int actionIndex)
            {
                ObjectPath = objectPath;
                FsmName = fsmName;
                StateName = stateName;
                ActionIndex = actionIndex;
                WholeFsm = string.IsNullOrEmpty(stateName) && actionIndex < 0;
                Key = BuildKey(objectPath, fsmName, stateName, actionIndex);
            }
        }

        public void Initialize(TranslationContext ctx)
        {
            this.translations = ctx.Translations;
            BuildTargets();
        }

        public void ResetRuntimeState()
        {
            ClearRuntimeCaches();
        }

        private bool UpdateForCurrentScene()
        {
            return UpdateForScene(Application.loadedLevelName);
        }

        private bool UpdateForScene(string currentScene)
        {
            if (targets.Count == 0)
                return false;

            bool isMainMenu = currentScene == "MainMenu";
            bool isGame = currentScene == "GAME";
            bool isIntro = currentScene == "Intro";
            if (!isMainMenu && !isGame && !isIntro)
                return false;

            bool changed = ApplySceneTargets(currentScene);
            if (changed)
                CoreConsole.Print("[FsmTextHook] Aplicou traduções FSM fixas em " + currentScene);

            return changed;
        }

        private void BuildTargets()
        {
            targets.Clear();

            Dictionary<string, FsmTarget> byKey = new Dictionary<string, FsmTarget>();
            AddBuiltInTargets(byKey);

            targets.AddRange(byKey.Values);
            for (int i = 0; i < targets.Count; i++)
            {
                SortRules(targets[i].Rules);
                if (targets[i].BuildRules != null) SortRules(targets[i].BuildRules);
            }
        }

        private void AddTargetRule(Dictionary<string, FsmTarget> byKey, string objectPath, string fsmName, string stateName, int actionIndex, string source)
        {
            if (byKey == null || string.IsNullOrEmpty(objectPath) || string.IsNullOrEmpty(source))
                return;

            if (translations == null ||
                !translations.TryGetBuildStringPiece(source, out var piece, out var translation))
                return;

            string key = BuildKey(objectPath, fsmName, stateName, actionIndex);
            FsmTarget target;
            if (!byKey.TryGetValue(key, out target))
            {
                target = new FsmTarget(objectPath, fsmName, stateName, actionIndex);
                byKey[key] = target;
            }

            var rule = translation == null ? null : new FsmRule(source, translation);
            if (piece != translation && target.BuildRules == null)
                target.BuildRules = new List<FsmRule>(target.Rules);
            if (target.BuildRules != null)
                target.BuildRules.Add(piece == translation ? rule : new FsmRule(source, piece));
            if (rule != null) target.Rules.Add(rule);
        }

        private static string BuildKey(string objectPath, string fsmName, string stateName, int actionIndex)
        {
            return (objectPath ?? string.Empty)
                + "|"
                + (fsmName ?? string.Empty)
                + "|"
                + (stateName ?? string.Empty)
                + "|"
                + actionIndex.ToString();
        }

        private static void SortRules(List<FsmRule> rules)
        {
            rules.Sort(delegate (FsmRule a, FsmRule b)
            {
                int len = b.Source.Length.CompareTo(a.Source.Length);
                if (len != 0)
                    return len;

                return string.Compare(a.Source, b.Source, System.StringComparison.Ordinal);
            });
        }

        // Retain Unity objects only for this pass. PostLoad must see newly created
        // objects, including ones that were missing during the early GAME pass.
        private sealed class SceneIndex
        {
            private readonly Dictionary<string, List<GameObject>> objects;
            private readonly Dictionary<GameObject, PlayMakerArrayListProxy[]> proxies =
                new Dictionary<GameObject, PlayMakerArrayListProxy[]>();

            public SceneIndex(HashSet<string> paths)
            {
                objects = LocalizationUtils.IndexGameObjectsIncludingInactive(paths);
            }

            public List<GameObject> All(string path) => objects[path];

            public GameObject Nearest(string path, out bool exact)
            {
                exact = true;
                while (true)
                {
                    GameObject first = null;
                    foreach (var go in objects[path])
                    {
                        if (go == null) continue;
                        if (go.activeInHierarchy) return go;
                        if (first == null) first = go;
                    }
                    if (first != null) return first;
                    exact = false;
                    int slash = path.LastIndexOf('/');
                    if (slash < 0) return null;
                    path = path.Substring(0, slash);
                }
            }

            public PlayMakerArrayListProxy[] ProxiesUnder(GameObject root)
            {
                if (!proxies.TryGetValue(root, out var found))
                {
                    found = root.GetComponentsInChildren<PlayMakerArrayListProxy>(true);
                    proxies.Add(root, found);
                }
                return found;
            }
        }

        private bool ApplySceneTargets(string currentScene)
        {
            var paths = new HashSet<string>();
            foreach (FsmTarget target in targets)
            {
                if (resolvedTargets.Contains(target.Key) || !IsTargetForScene(target, currentScene))
                    continue;

                // Include ancestors for prefix matches and inactive fallback roots.
                string path = target.ObjectPath;
                while (paths.Add(path))
                {
                    int slash = path.LastIndexOf('/');
                    if (slash < 0) break;
                    path = path.Substring(0, slash);
                }
            }
            if (paths.Count == 0) return false;

            var index = new SceneIndex(paths);
            bool changed = false;
            foreach (FsmTarget target in targets)
            {
                if (resolvedTargets.Contains(target.Key) || !IsTargetForScene(target, currentScene))
                    continue;

                try
                {
                    changed |= ApplyTarget(target, index, out bool resolved);
                    if (resolved) resolvedTargets.Add(target.Key);
                }
                catch (System.Exception ex)
                {
                    if (warnedTargets.Add(target.Key))
                        CoreConsole.Warning("[FsmTextHook] Alvo FSM falhou uma vez '" + target.Key + "': " + ex.Message);
                }
                finally
                {
                    // Rules are local to a single target. Reuse the dictionary storage.
                    translationCache.Clear();
                    buildStringCache.Clear();
                }
            }
            return changed;
        }

        private bool ApplyTarget(FsmTarget target, SceneIndex index, out bool resolved)
        {
            resolved = false;
            bool changed = false;
            if (target.WholeFsm)
            {
                GameObject root = index.Nearest(target.ObjectPath, out bool exact);
                if (root == null) return false;
                var fsms = GetFsmsForWholeTarget(target, root, exact);
                resolved = fsms.Count > 0;
                changed |= TranslateArrayListProxiesForTarget(target, root, index, ref resolved);
                foreach (var fsm in fsms)
                    changed |= TranslateWholeFsm(fsm, target);
                changed |= TranslateTextMeshesForTarget(target, root, ref resolved);
                return changed;
            }

            foreach (var fsm in GetFsmsForIndexedTarget(target, index))
            {
                if (!IsFsmReady(fsm) || fsm.FsmStates == null)
                    continue;

                var state = FindState(fsm, target.StateName);
                if (state == null || state.Actions == null || target.ActionIndex < 0 || target.ActionIndex >= state.Actions.Length)
                    continue;

                resolved = true;
                changed |= TranslateAction(state.Actions[target.ActionIndex], target);
            }
            return changed;
        }

        private bool TranslateWholeFsm(PlayMakerFSM fsm, FsmTarget target)
        {
            if (!IsFsmReady(fsm))
                return false;

            bool changed = false;
            if (fsm.FsmVariables != null && fsm.FsmVariables.StringVariables != null)
            {
                HutongGames.PlayMaker.FsmString[] variables = fsm.FsmVariables.StringVariables;
                for (int i = 0; i < variables.Length; i++)
                {
                    changed |= TranslateFsmString(variables[i], target);
                }
            }

            if (fsm.FsmStates != null)
            {
                for (int i = 0; i < fsm.FsmStates.Length; i++)
                {
                    HutongGames.PlayMaker.FsmState state = fsm.FsmStates[i];
                    if (state == null || state.Actions == null)
                        continue;

                    for (int j = 0; j < state.Actions.Length; j++)
                    {
                        changed |= TranslateAction(state.Actions[j], target);
                    }
                }
            }

            TextMesh textMesh = fsm.GetComponent<TextMesh>();
            if (textMesh != null && TranslateString(textMesh.text, target, out string translatedTextMesh))
            {
                textMesh.text = translatedTextMesh;
                changed = true;
            }

            return changed;
        }

        private bool TranslateTextMeshesForTarget(FsmTarget target, GameObject root, ref bool resolved)
        {
            bool changed = false;
            foreach (var mesh in root.GetComponentsInChildren<TextMesh>(true))
            {
                if (mesh == null || !IsObjectPathMatch(LocalizationUtils.GetGameObjectPath(mesh.gameObject), target.ObjectPath))
                    continue;
                resolved = true;
                if (!TranslateString(mesh.text, target, out string translated)) continue;
                mesh.text = translated;
                changed = true;
            }
            return changed;
        }

        private bool TranslateAction(object action, FsmTarget target)
        {
            if (action == null)
                return false;

            // Replace the input on this action without writing into a shared variable.
            if (action is HutongGames.PlayMaker.Actions.SetStringValue setString)
            {
                if (setString.stringValue == null || !TranslateString(setString.stringValue.Value, target, out var translated))
                    return false;
                setString.stringValue = translated;
                return true;
            }

            bool changed = false;
            changed |= TranslateBuildString(action, target);
            changed |= TranslateArrayListGetProxy(action, target);
            changed |= TranslateActionDirectStringFields(action, target);
            changed |= TranslateActionFsmStringFields(action, target);
            return changed;
        }

        private bool TranslateBuildString(object action, FsmTarget target)
        {
            if (!FsmUtils.IsBuildStringAction(action))
                return false;

            FieldInfo stringPartsField = FsmUtils.GetStringPartsField(action);
            if (stringPartsField == null)
                return false;

            bool changed = false;
            object stringPartsValue = stringPartsField.GetValue(action);

            HutongGames.PlayMaker.FsmString[] parts = stringPartsValue as HutongGames.PlayMaker.FsmString[];
            if (parts != null)
            {
                changed |= TranslateBuildStringPatternPieces(parts);

                for (int i = 0; i < parts.Length; i++)
                {
                    changed |= TranslateFsmString(parts[i], target, buildString: true);
                }

                return changed;
            }

            string[] literalParts = stringPartsValue as string[];
            if (literalParts == null)
                return false;

            changed |= TranslateBuildStringPatternPieces(literalParts);

            for (int i = 0; i < literalParts.Length; i++)
            {
                if (!TranslateString(literalParts[i], target, out string translated, buildString: true))
                    continue;

                literalParts[i] = translated;
                changed = true;
            }

            if (changed)
                stringPartsField.SetValue(action, literalParts);

            return changed;
        }

        private bool TranslateBuildStringPatternPieces(HutongGames.PlayMaker.FsmString[] parts)
        {
            if (parts == null || translations == null)
                return false;

            bool changed = false;
            bool[] translatedParts = new bool[parts.Length];

            for (int i = 0; i < parts.Length; i++)
            {
                if (translatedParts[i] || parts[i] == null || string.IsNullOrEmpty(parts[i].Value))
                    continue;

                for (int j = i + 1; j < parts.Length; j++)
                {
                    if (translatedParts[j] || parts[j] == null || string.IsNullOrEmpty(parts[j].Value))
                        continue;

                    string translationLeft;
                    string translationRight;
                    if (!translations.TryGetPatternPieceTranslation(parts[i].Value, parts[j].Value, out translationLeft, out translationRight))
                        continue;

                    string newLeft = PreserveOuterWhitespace(parts[i].Value, translationLeft);
                    string newRight = PreserveOuterWhitespace(parts[j].Value, translationRight);

                    if (parts[i].Value != newLeft)
                    {
                        parts[i].Value = newLeft;
                        changed = true;
                    }

                    if (parts[j].Value != newRight)
                    {
                        parts[j].Value = newRight;
                        changed = true;
                    }

                    translatedParts[i] = true;
                    translatedParts[j] = true;
                    break;
                }
            }

            return changed;
        }

        private bool TranslateBuildStringPatternPieces(string[] parts)
        {
            if (parts == null || translations == null)
                return false;

            bool changed = false;
            bool[] translatedParts = new bool[parts.Length];

            for (int i = 0; i < parts.Length; i++)
            {
                if (translatedParts[i] || string.IsNullOrEmpty(parts[i]))
                    continue;

                for (int j = i + 1; j < parts.Length; j++)
                {
                    if (translatedParts[j] || string.IsNullOrEmpty(parts[j]))
                        continue;

                    string translationLeft;
                    string translationRight;
                    if (!translations.TryGetPatternPieceTranslation(parts[i], parts[j], out translationLeft, out translationRight))
                        continue;

                    string newLeft = PreserveOuterWhitespace(parts[i], translationLeft);
                    string newRight = PreserveOuterWhitespace(parts[j], translationRight);

                    if (parts[i] != newLeft)
                    {
                        parts[i] = newLeft;
                        changed = true;
                    }

                    if (parts[j] != newRight)
                    {
                        parts[j] = newRight;
                        changed = true;
                    }

                    translatedParts[i] = true;
                    translatedParts[j] = true;
                    break;
                }
            }

            return changed;
        }

        private static string PreserveOuterWhitespace(string original, string replacement)
        {
            if (string.IsNullOrEmpty(original) || replacement == null)
                return replacement;

            int leading = 0;
            while (leading < original.Length && char.IsWhiteSpace(original[leading]))
                leading++;

            int trailing = original.Length - 1;
            while (trailing >= leading && char.IsWhiteSpace(original[trailing]))
                trailing--;

            string prefix = leading > 0 ? original.Substring(0, leading) : string.Empty;
            string suffix = trailing < original.Length - 1 ? original.Substring(trailing + 1) : string.Empty;
            return prefix + replacement + suffix;
        }

        private bool TranslateArrayListGetProxy(object action, FsmTarget target)
        {
            if (action == null || action.GetType().Name != "ArrayListGet")
                return false;

            PlayMakerArrayListProxy proxy = GetArrayListGetProxy(action);
            return TranslateArrayListProxy(proxy, target);
        }

        private bool TranslateActionDirectStringFields(object action, FsmTarget target)
        {
            if (action == null)
                return false;

            bool changed = false;
            FieldInfo[] fields = FsmUtils.GetFields(action.GetType());
            for (int i = 0; i < fields.Length; i++)
            {
                FieldInfo field = fields[i];
                if (field == null || field.IsStatic || field.FieldType != typeof(string))
                    continue;

                if (!IsTranslatableDirectStringField(field.Name))
                    continue;

                string value;
                try
                {
                    value = field.GetValue(action) as string;
                }
                catch
                {
                    continue;
                }

                if (!TranslateString(value, target, out string translated))
                    continue;

                field.SetValue(action, translated);
                changed = true;
            }

            return changed;
        }

        private bool TranslateActionFsmStringFields(object action, FsmTarget target)
        {
            if (action == null)
                return false;

            bool changed = false;
            FieldInfo[] fields = FsmUtils.GetFields(action.GetType());
            for (int i = 0; i < fields.Length; i++)
            {
                FieldInfo field = fields[i];
                if (field == null || field.IsStatic || ShouldSkipActionField(field))
                    continue;

                object value;
                try
                {
                    value = field.GetValue(action);
                }
                catch
                {
                    continue;
                }

                HutongGames.PlayMaker.FsmString fsmString = value as HutongGames.PlayMaker.FsmString;
                if (fsmString != null)
                {
                    changed |= TranslateFsmString(fsmString, target);
                    continue;
                }

                HutongGames.PlayMaker.FsmString[] fsmStrings = value as HutongGames.PlayMaker.FsmString[];
                if (fsmStrings != null)
                {
                    for (int j = 0; j < fsmStrings.Length; j++)
                    {
                        changed |= TranslateFsmString(fsmStrings[j], target);
                    }

                    continue;
                }

                if (ShouldScanNestedFsmValue(value))
                    changed |= TranslateNestedFsmStringFields(value, target);
            }

            return changed;
        }

        private bool TranslateNestedFsmStringFields(object instance, FsmTarget target)
        {
            if (instance == null)
                return false;

            bool changed = false;
            FieldInfo[] fields = FsmUtils.GetFields(instance.GetType());
            for (int i = 0; i < fields.Length; i++)
            {
                FieldInfo field = fields[i];
                if (field == null || field.IsStatic || ShouldSkipActionField(field))
                    continue;

                object value;
                try
                {
                    value = field.GetValue(instance);
                }
                catch
                {
                    continue;
                }

                HutongGames.PlayMaker.FsmString fsmString = value as HutongGames.PlayMaker.FsmString;
                if (fsmString != null)
                {
                    changed |= TranslateFsmString(fsmString, target);
                    continue;
                }

                HutongGames.PlayMaker.FsmString[] fsmStrings = value as HutongGames.PlayMaker.FsmString[];
                if (fsmStrings == null)
                    continue;

                for (int j = 0; j < fsmStrings.Length; j++)
                {
                    changed |= TranslateFsmString(fsmStrings[j], target);
                }
            }

            return changed;
        }

        private bool TranslateArrayListProxiesForTarget(FsmTarget target, GameObject root, SceneIndex index, ref bool resolved)
        {
            string expectedReference = GetLastPathSegment(target.ObjectPath);
            Transform current = root.transform;
            for (int depth = 0; current != null && depth < 6; depth++, current = current.parent)
            {
                bool found = false;
                bool changed = false;
                foreach (var proxy in index.ProxiesUnder(current.gameObject))
                {
                    if (proxy == null || proxy.gameObject == null) continue;
                    if (!TextMatchesExact(proxy.referenceName, expectedReference)
                        && !IsObjectPathMatch(LocalizationUtils.GetGameObjectPath(proxy.gameObject), target.ObjectPath))
                        continue;

                    found = true;
                    changed |= TranslateArrayListProxy(proxy, target);
                }

                // Only the nearest matching set belongs to this target.
                if (found)
                {
                    resolved = true;
                    return changed;
                }
            }
            return false;
        }

        private bool TranslateArrayListProxy(PlayMakerArrayListProxy proxy, FsmTarget target)
        {
            if (proxy == null)
                return false;

            bool changed = false;
            changed |= TranslateArrayList(proxy._arrayList, target);
            changed |= TranslateStringList(proxy.preFillStringList, target);
            return changed;
        }

        private bool TranslateArrayList(ArrayList list, FsmTarget target)
        {
            if (list == null || list.Count == 0)
                return false;

            bool changed = false;
            for (int i = 0; i < list.Count; i++)
            {
                string value = list[i] as string;
                if (string.IsNullOrEmpty(value))
                    continue;

                if (!TranslateString(value, target, out string translated))
                    continue;

                list[i] = translated;
                changed = true;
            }

            return changed;
        }

        private bool TranslateStringList(List<string> list, FsmTarget target)
        {
            if (list == null || list.Count == 0)
                return false;

            bool changed = false;
            for (int i = 0; i < list.Count; i++)
            {
                string value = list[i];
                if (string.IsNullOrEmpty(value))
                    continue;

                if (!TranslateString(value, target, out string translated))
                    continue;

                list[i] = translated;
                changed = true;
            }

            return changed;
        }

        private static bool IsTargetForScene(FsmTarget target, string currentScene)
        {
            if (target == null)
                return false;

            bool mainMenuTarget = target.ObjectPath.StartsWith("Radio/", System.StringComparison.Ordinal);
            if (currentScene == "MainMenu")
                return mainMenuTarget;

            bool introTarget = TextMatchesExact(target.ObjectPath, "Intro")
                || target.ObjectPath.StartsWith("Intro/", System.StringComparison.Ordinal);
            if (currentScene == "GAME")
                return !mainMenuTarget && !introTarget;

            if (currentScene == "Intro")
                return introTarget;

            return false;
        }

        private bool TranslateFsmString(HutongGames.PlayMaker.FsmString fsmString, FsmTarget target, bool buildString = false)
        {
            if (fsmString == null)
                return false;

            string value = fsmString.Value;
            if (!TranslateString(value, target, out string translated, buildString))
                return false;

            fsmString.Value = translated;
            return true;
        }

        private bool TranslateString(string value, FsmTarget target, out string translated, bool buildString = false)
        {
            translated = value;
            if (string.IsNullOrEmpty(value) || target == null)
                return false;

            bool usePieces = buildString && target.BuildRules != null;
            var rules = usePieces ? target.BuildRules : target.Rules;
            if (rules.Count == 0) return false;
            var cache = usePieces ? buildStringCache : translationCache;
            if (cache.TryGetValue(value, out translated))
                return translated != value;

            string result = ApplyRules(value, rules);
            cache[value] = result;
            // An action and its proxy can both expose the same translated string.
            if (result != value)
                cache[result] = result;

            translated = result;
            return result != value;
        }

        private static string ApplyRules(string value, List<FsmRule> rules)
        {
            if (string.IsNullOrEmpty(value))
                return value;

            StringBuilder builder = null;
            int index = 0;
            while (index < value.Length)
            {
                FsmRule match = FindRuleAt(value, index, rules);
                if (match == null)
                {
                    if (builder != null)
                        builder.Append(value[index]);

                    index++;
                    continue;
                }

                if (builder == null)
                    builder = new StringBuilder(value.Length + 16).Append(value, 0, index);

                AppendTranslation(builder, match.Translation);
                index += match.Source.Length;
            }

            return builder == null ? value : builder.ToString();
        }

        private static FsmRule FindRuleAt(string value, int index, List<FsmRule> rules)
        {
            for (int i = 0; i < rules.Count; i++)
            {
                FsmRule rule = rules[i];
                if (!MatchesAt(value, index, rule.Source))
                    continue;

                if (!HasTranslationBoundary(value, index, rule.Source))
                    continue;

                if (IsAlreadyTranslatedOccurrence(value, index, rule))
                    continue;

                return rule;
            }

            return null;
        }

        private static bool IsAlreadyTranslatedOccurrence(string value, int sourceIndex, FsmRule rule)
        {
            if (string.IsNullOrEmpty(value) || rule == null || string.IsNullOrEmpty(rule.Source) || string.IsNullOrEmpty(rule.Translation))
                return false;

            int translationSourceIndex = 0;
            while ((translationSourceIndex = rule.Translation.IndexOf(rule.Source, translationSourceIndex, System.StringComparison.OrdinalIgnoreCase)) >= 0)
            {
                int translationStart = sourceIndex - translationSourceIndex;
                if (translationStart >= 0
                    && translationStart + rule.Translation.Length <= value.Length
                    && string.Compare(value, translationStart, rule.Translation, 0, rule.Translation.Length, System.StringComparison.OrdinalIgnoreCase) == 0)
                {
                    return true;
                }

                translationSourceIndex += rule.Source.Length;
            }

            return false;
        }

        private static bool MatchesAt(string value, int index, string source)
        {
            if (string.IsNullOrEmpty(source) || index + source.Length > value.Length)
                return false;

            return string.Compare(value, index, source, 0, source.Length, System.StringComparison.OrdinalIgnoreCase) == 0;
        }

        private static bool HasTranslationBoundary(string value, int index, string source)
        {
            int length = string.IsNullOrEmpty(source) ? 0 : source.Length;
            char before = index > 0 ? value[index - 1] : '\0';
            char after = index + length < value.Length ? value[index + length] : '\0';

            if (index > 0 && IsWordChar(before) && IsWordChar(value[index]) && !IsUnitSuffixAfterNumber(before, source))
                return false;

            if (index + length < value.Length && IsWordChar(value[index + length - 1]) && IsWordChar(after))
                return false;

            return true;
        }

        private static bool IsUnitSuffixAfterNumber(char before, string source)
        {
            return char.IsDigit(before)
                && !string.IsNullOrEmpty(source)
                && source.StartsWith("km/h", System.StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsWordChar(char value)
        {
            return char.IsLetterOrDigit(value) || value == '_';
        }

        private static void AppendTranslation(StringBuilder builder, string translation)
        {
            if (builder.Length > 0 && !string.IsNullOrEmpty(translation) && translation[0] == 'ª' && char.IsWhiteSpace(builder[builder.Length - 1]))
                builder.Length--;

            builder.Append(translation);
        }

        // Indexed targets can match several GameObjects sharing one hierarchy path
        // (e.g. TV forecast page 188 slots), so resolve every matching FSM, not one.
        private static List<PlayMakerFSM> GetFsmsForIndexedTarget(FsmTarget target, SceneIndex index)
        {
            var result = new List<PlayMakerFSM>();
            foreach (var obj in index.All(target.ObjectPath))
            {
                // MSC can place multiple matching FSMs on one object.
                if (obj == null) continue;
                foreach (var fsm in obj.GetComponents<PlayMakerFSM>())
                    if (FsmMatches(fsm, target.FsmName, target.StateName))
                        result.Add(fsm);
            }

            if (result.Count == 0)
            {
                GameObject root = index.Nearest(target.ObjectPath, out _);
                if (root != null)
                    AddMatchingDescendants(root, target, result, firstOnly: true);
            }
            return result;
        }

        private static List<PlayMakerFSM> GetFsmsForWholeTarget(FsmTarget target, GameObject root, bool exact)
        {
            var result = new List<PlayMakerFSM>();
            if (exact)
            {
                foreach (var fsm in root.GetComponents<PlayMakerFSM>())
                    if (FsmMatches(fsm, target.FsmName, target.StateName))
                        result.Add(fsm);
            }
            if (result.Count == 0)
                AddMatchingDescendants(root, target, result, firstOnly: false);
            return result;
        }

        private static void AddMatchingDescendants(GameObject root, FsmTarget target, List<PlayMakerFSM> result, bool firstOnly)
        {
            foreach (var fsm in root.GetComponentsInChildren<PlayMakerFSM>(true))
            {
                if (fsm == null || !IsObjectPathMatch(LocalizationUtils.GetGameObjectPath(fsm.gameObject), target.ObjectPath))
                    continue;
                if (!FsmMatches(fsm, target.FsmName, target.StateName)) continue;
                result.Add(fsm);
                if (firstOnly) break;
            }
        }

        private static bool FsmMatches(PlayMakerFSM fsm, string fsmName, string stateName)
        {
            if (fsm == null)
                return false;

            if (!string.IsNullOrEmpty(fsmName) && FsmUtils.GetFsmName(fsm) != fsmName)
                return false;

            if (!string.IsNullOrEmpty(stateName) && FindState(fsm, stateName) == null)
                return false;

            return true;
        }

        private static HutongGames.PlayMaker.FsmState FindState(PlayMakerFSM fsm, string stateName)
        {
            if (fsm == null || fsm.FsmStates == null || string.IsNullOrEmpty(stateName))
                return null;

            for (int i = 0; i < fsm.FsmStates.Length; i++)
            {
                HutongGames.PlayMaker.FsmState state = fsm.FsmStates[i];
                if (state != null && state.Name == stateName)
                    return state;
            }

            return null;
        }

        private static bool IsObjectPathMatch(string actualPath, string rulePath)
        {
            if (actualPath == rulePath)
                return true;

            if (string.IsNullOrEmpty(actualPath) || string.IsNullOrEmpty(rulePath) || !actualPath.StartsWith(rulePath, System.StringComparison.Ordinal))
                return false;

            if (actualPath.Length == rulePath.Length)
                return true;

            char next = actualPath[rulePath.Length];
            return next == '/' || char.IsDigit(next);
        }

        private static PlayMakerArrayListProxy GetArrayListGetProxy(object action)
        {
            if (action == null)
                return null;

            FieldInfo proxyField = FsmUtils.GetField(action.GetType(), "proxy");
            return proxyField == null ? null : proxyField.GetValue(action) as PlayMakerArrayListProxy;
        }

        private bool IsFsmReady(PlayMakerFSM fsm)
        {
            if (fsm == null || fsm.Fsm == null)
                return false;

            if (!fsm.Fsm.Initialized)
            {
                int id = fsm.GetInstanceID();
                if (!initializedFsmIds.Contains(id))
                {
                    initializedFsmIds.Add(id);
                    try
                    {
                        fsm.Fsm.InitData();
                    }
                    catch
                    {
                        // Some FSMs are not safe to initialize early; their serialized actions can still be translated below.
                    }
                }
            }

            return fsm.FsmStates != null;
        }

        private static bool ShouldSkipActionField(FieldInfo field)
        {
            string name = field.Name;
            return name == "fsm"
                || name == "state"
                || name == "owner"
                || name == "fsmName"
                || name == "variableName"
                || name == "stringVariable"
                || name == "stringParts"
                || name == "result"
                || name == "storeResult"
                || name == "output"
                || name == "outputString"
                || name == "eventTarget"
                || name == "gameObject"
                || name == "target"
                || name == "targetObject";
        }

        private static bool ShouldScanNestedFsmValue(object value)
        {
            if (value == null)
                return false;

            System.Type type = value.GetType();
            if (type.IsPrimitive || type.IsEnum || type == typeof(string) || type.IsArray)
                return false;

            if (typeof(UnityEngine.Object).IsAssignableFrom(type))
                return false;

            string ns = type.Namespace ?? string.Empty;
            if (!ns.StartsWith("HutongGames.PlayMaker", System.StringComparison.Ordinal))
                return false;

            string typeName = type.Name;
            return typeName == "FsmVar"
                || typeName == "FsmProperty"
                || typeName == "NamedVariable";
        }

        private static string GetLastPathSegment(string path)
        {
            if (string.IsNullOrEmpty(path))
                return string.Empty;

            int slashIndex = path.LastIndexOf('/');
            return slashIndex >= 0 && slashIndex + 1 < path.Length
                ? path.Substring(slashIndex + 1)
                : path;
        }

        private static bool TextMatchesExact(string value, string expected)
        {
            return string.Equals(value, expected, System.StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsTranslatableDirectStringField(string fieldName)
        {
            return fieldName == "stringValue" || fieldName == "text" || fieldName == "m_stringGenerated";
        }

        private void ClearRuntimeCaches()
        {
            translationCache.Clear();
            buildStringCache.Clear();
            resolvedTargets.Clear();
            warnedTargets.Clear();
            initializedFsmIds.Clear();
        }
    }
}
