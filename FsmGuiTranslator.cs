using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace MSC_Localization_Core
{
    /// <summary>
    /// Translates the HUD Interaction and Subtitles meshes by splicing a translation
    /// action right after each PlayMaker SetProperty that writes a TextMesh's "text".
    ///
    /// Both indicators share the same FSM shape: an "SetText" FSM contains a state
    /// with two SetProperty actions - one writing the visible TextMesh, the other the
    /// child Shadow TextMesh - both sourced from a global FsmString (GUIinteraction
    /// or GUIsubtitle). Splicing once per state injects translation after both calls,
    /// so primary + shadow are covered without any per-frame polling.
    ///
    /// Strategy:
    ///   1. At InitialPass, for each target (ObjectPath + FsmName + StateName), find
    ///      the GameObject, the named FSM, and the named state. For every SetProperty
    ///      action in that state whose property is "text" and whose target resolves
    ///      to a TextMesh, splice a TranslateTextMeshAction directly after it. When
    ///      the FSM runs the state, SetProperty writes the source string, then our
    ///      injected action immediately translates the TextMesh's text in place.
    ///   2. Once a target's state has been walked, it is never revisited (the splice
    ///      is idempotent under F8 reload via the in-state guard below).
    /// </summary>
    public class FsmGuiTranslator : ITranslationSurface
    {
        public string Name { get { return "FsmGuiTranslator"; } }
        public SurfaceCadence Cadence { get { return SurfaceCadence.Slow; } }
        public bool IsComplete { get { return processedTargets.Count >= targets.Length; } }

        private TranslationDictionary translations;

        private sealed class IndicatorTarget
        {
            public readonly string ObjectPath;
            public readonly string FsmName;
            public readonly string StateName;
            public readonly string Key;

            public IndicatorTarget(string objectPath, string fsmName, string stateName)
            {
                ObjectPath = objectPath;
                FsmName = fsmName;
                StateName = stateName;
                Key = objectPath + "|" + fsmName + "|" + stateName;
            }
        }

        private readonly IndicatorTarget[] targets = new IndicatorTarget[]
        {
            new IndicatorTarget("GUI/Indicators/Partname",       "Partname", "On"),
            new IndicatorTarget("GUI/Indicators/Interaction",    "SetText",  "State 1"),
            new IndicatorTarget("GUI/Indicators/RallyCountdown", "SetText",  "State 1"),
            new IndicatorTarget("GUI/Indicators/Gear",           "SetText",  "State 1"),
            new IndicatorTarget("GUI/Indicators/Subtitles",      "SetText",  "State 3"),
        };

        private readonly HashSet<string> processedTargets = new HashSet<string>();

        // Tracks FSM instances we've already asked PlayMaker to deserialize. Inactive
        // GameObjects' FSMs leave action runtime data uninitialized until first use,
        // so reflection on SetProperty.targetProperty NRE-s without an explicit
        // InitData() call. Same pattern as FsmTextHook.IsFsmReady.
        private readonly HashSet<int> initializedFsmIds = new HashSet<int>();

        // Subset of target keys whose state should also get a RefreshPartnameLayoutAction
        // appended at the end of the action list. These are the indicators whose visible
        // line count contributes to Partname's vertical offset.
        private readonly HashSet<string> layoutContributorKeys = new HashSet<string>
        {
            "GUI/Indicators/Partname|Partname|On",
            "GUI/Indicators/Subtitles|SetText|State 3",
        };

        // Shared helper that captures Partname's base position once and applies the
        // line-count-driven Y offset. All injected RefreshPartnameLayoutAction
        // instances share this single helper so they see a consistent base position.
        private readonly PartnameLayoutHelper layoutHelper = new PartnameLayoutHelper();

        internal void BindLayoutDriver(LateUpdateHandler driver)
        {
            layoutHelper.Driver = driver;
        }

        public void Initialize(TranslationContext ctx)
        {
            translations = ctx.Translations;
        }

        public int InitialPass()
        {
            return ProcessAllTargets();
        }

        public int MonitorTick(float deltaTime)
        {
            return ProcessAllTargets();
        }

        public void Reset()
        {
            processedTargets.Clear();
            initializedFsmIds.Clear();
            layoutHelper.Reset();
        }

        public void ClearTranslations()
        {
            // No owned translation data; just drop runtime state so the next pass
            // re-walks and re-confirms the splice is in place.
            Reset();
        }

        private int ProcessAllTargets()
        {
            int totalInjected = 0;
            for (int i = 0; i < targets.Length; i++)
            {
                IndicatorTarget t = targets[i];
                if (processedTargets.Contains(t.Key))
                    continue;

                try
                {
                    GameObject go = LocalizationUtils.FindGameObjectIncludingInactive(t.ObjectPath);
                    if (go == null) continue;

                    PlayMakerFSM fsm = FindFsmByName(go, t.FsmName);
                    if (fsm == null) continue;

                    // Inactive FSMs leave serialized action fields uninitialized; force
                    // deserialization so reflection on targetProperty etc. is safe.
                    if (!EnsureFsmInitialized(fsm) || fsm.FsmStates == null) continue;

                    HutongGames.PlayMaker.FsmState state = FindState(fsm, t.StateName);
                    if (state == null || state.Actions == null) continue;

                    bool appendLayout = layoutContributorKeys.Contains(t.Key);
                    int injected = SpliceTranslationActionsInto(state, appendLayout);
                    if (injected > 0)
                        CoreConsole.Print($"[FsmGuiTranslator] Injetou {injected} ação(ões) em {t.ObjectPath} ({t.FsmName}/{t.StateName})");

                    processedTargets.Add(t.Key);
                    totalInjected += injected;
                }
                catch (System.Exception ex)
                {
                    // Per-target catch so one bad target doesn't abort the rest of the loop.
                    // Don't mark processed: we'll retry next tick once the FSM is ready.
                    CoreConsole.Error($"[FsmGuiTranslator] Falha ao processar {t.ObjectPath} ({t.FsmName}/{t.StateName}): {ex.Message}");
                }
            }
            return totalInjected;
        }

        private static PlayMakerFSM FindFsmByName(GameObject go, string fsmName)
        {
            PlayMakerFSM[] fsms = go.GetComponents<PlayMakerFSM>();
            for (int i = 0; i < fsms.Length; i++)
            {
                if (fsms[i] != null && FsmUtils.GetFsmName(fsms[i]) == fsmName)
                    return fsms[i];
            }
            return null;
        }

        private bool EnsureFsmInitialized(PlayMakerFSM fsm)
        {
            if (fsm == null || fsm.Fsm == null) return false;
            if (fsm.Fsm.Initialized) return true;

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
                    // Some FSMs are not safe to early-init; skip and retry next tick
                    // (id stays in the set so we don't loop forever).
                }
            }
            return fsm.FsmStates != null;
        }

        private static HutongGames.PlayMaker.FsmState FindState(PlayMakerFSM fsm, string stateName)
        {
            HutongGames.PlayMaker.FsmState[] states = fsm.FsmStates;
            for (int i = 0; i < states.Length; i++)
            {
                if (states[i] != null && states[i].Name == stateName)
                    return states[i];
            }
            return null;
        }

        private int SpliceTranslationActionsInto(HutongGames.PlayMaker.FsmState state, bool appendLayoutAction)
        {
            HutongGames.PlayMaker.FsmStateAction[] oldActions = state.Actions;

            // F8-reload guard: if this state already carries one of our injected
            // actions (translation or layout), the previous injection is still in
            // place. The translations reference and layoutHelper instance are stable
            // across reloads, so updated translations and base positions are picked
            // up automatically.
            bool hasInjectedAction = false;
            List<TranslateTextMeshAction> existingTextActions = null;
            for (int i = 0; i < oldActions.Length; i++)
            {
                TranslateTextMeshAction textAction = oldActions[i] as TranslateTextMeshAction;
                if (textAction != null)
                {
                    hasInjectedAction = true;
                    if (existingTextActions == null)
                        existingTextActions = new List<TranslateTextMeshAction>();
                    existingTextActions.Add(textAction);
                    continue;
                }

                if (oldActions[i] is RefreshPartnameLayoutAction)
                    hasInjectedAction = true;
            }

            if (hasInjectedAction)
            {
                ActivateInjectedTextActionsIfStateActive(state, existingTextActions);
                return 0;
            }

            List<HutongGames.PlayMaker.FsmStateAction> newActions = null;
            List<TranslateTextMeshAction> injectedTextActions = null;
            int injected = 0;

            for (int ai = 0; ai < oldActions.Length; ai++)
            {
                HutongGames.PlayMaker.FsmStateAction action = oldActions[ai];
                if (newActions != null)
                    newActions.Add(action);

                if (action == null) continue;
                if (action.GetType().Name != "SetProperty") continue;

                TranslateTextMeshAction inj = BuildInjectionAction(action);
                if (inj == null) continue;

                // First match in this state - lazy-init the new action list with
                // everything seen so far.
                if (newActions == null)
                {
                    newActions = new List<HutongGames.PlayMaker.FsmStateAction>(oldActions.Length + 3);
                    for (int j = 0; j <= ai; j++)
                        newActions.Add(oldActions[j]);
                }
                newActions.Add(inj);
                if (injectedTextActions == null)
                    injectedTextActions = new List<TranslateTextMeshAction>();
                injectedTextActions.Add(inj);
                injected++;
            }

            // Append the layout-refresh action at the very end for layout-contributing
            // states. Runs after every other action in the state, so the TextMesh
            // contents it reads are final (post-translation). Injected even when no
            // translation splices fired, since this state may still need to drive
            // Partname's offset when its line count changes.
            if (appendLayoutAction)
            {
                if (newActions == null)
                {
                    newActions = new List<HutongGames.PlayMaker.FsmStateAction>(oldActions.Length + 1);
                    for (int j = 0; j < oldActions.Length; j++)
                        newActions.Add(oldActions[j]);
                }
                newActions.Add(new RefreshPartnameLayoutAction { helper = layoutHelper });
                injected++;
            }

            if (newActions != null)
            {
                state.Actions = newActions.ToArray();
                ActivateInjectedTextActionsIfStateActive(state, injectedTextActions);
            }

            return injected;
        }

        private static void ActivateInjectedTextActionsIfStateActive(
            HutongGames.PlayMaker.FsmState state,
            List<TranslateTextMeshAction> injectedTextActions)
        {
            if (state == null || injectedTextActions == null || !state.Active || state.ActiveActions == null)
                return;

            for (int i = 0; i < injectedTextActions.Count; i++)
            {
                TranslateTextMeshAction action = injectedTextActions[i];
                if (action == null || state.ActiveActions.Contains(action))
                    continue;

                state.ActiveActions.Add(action);
                action.Active = true;
                action.Finished = false;
                action.Init(state);
                action.Entered = true;
                action.OnEnter();
            }
        }

        private TranslateTextMeshAction BuildInjectionAction(HutongGames.PlayMaker.FsmStateAction setPropertyAction)
        {
            FieldInfo targetPropertyField = FsmUtils.GetField(setPropertyAction.GetType(), "targetProperty");
            if (targetPropertyField == null) return null;

            object targetProperty = targetPropertyField.GetValue(setPropertyAction);
            if (targetProperty == null) return null;

            FieldInfo propertyNameField = FsmUtils.GetField(targetProperty.GetType(), "PropertyName");
            if (propertyNameField == null) return null;

            string propertyName = propertyNameField.GetValue(targetProperty) as string;
            if (string.IsNullOrEmpty(propertyName)
                || !string.Equals(propertyName, "text", System.StringComparison.OrdinalIgnoreCase))
                return null;

            TextMesh textMesh = ResolveTargetTextMesh(targetProperty);
            if (textMesh == null) return null;

            // Mirror the host SetProperty's everyFrame flag. When SetProperty is one-shot,
            // it self-Finishes and the state can transition on FINISHED only if we
            // Finish() too. When it's per-frame, it never Finishes (and rewrites the
            // source every frame), so we must stay un-finished to keep OnUpdate firing
            // and re-translating. Default to one-shot (Finish) if the field is missing
            // so a renamed PlayMaker field can't silently block FINISHED transitions.
            bool sourceEveryFrame = false;
            FieldInfo everyFrameField = FsmUtils.GetField(setPropertyAction.GetType(), "everyFrame");
            if (everyFrameField != null)
            {
                object v = everyFrameField.GetValue(setPropertyAction);
                if (v is bool b) sourceEveryFrame = b;
            }

            return new TranslateTextMeshAction
            {
                target = textMesh,
                translations = translations,
                label = textMesh.gameObject != null ? textMesh.gameObject.name : "?",
                finishOnEnter = !sourceEveryFrame,
            };
        }

        // PlayMaker's FsmProperty.TargetObject can resolve to either the component
        // directly (when the user picks a TextMesh in the editor) or to the parent
        // GameObject. Handle both shapes.
        private static TextMesh ResolveTargetTextMesh(object targetProperty)
        {
            FieldInfo targetObjectField = FsmUtils.GetField(targetProperty.GetType(), "TargetObject");
            if (targetObjectField == null) return null;

            HutongGames.PlayMaker.FsmObject fsmObject = targetObjectField.GetValue(targetProperty) as HutongGames.PlayMaker.FsmObject;
            if (fsmObject == null) return null;

            UnityEngine.Object unityObject = fsmObject.Value;
            if (unityObject == null) return null;

            TextMesh asTextMesh = unityObject as TextMesh;
            if (asTextMesh != null) return asTextMesh;

            GameObject asGameObject = unityObject as GameObject;
            return asGameObject != null ? asGameObject.GetComponent<TextMesh>() : null;
        }

        /// <summary>
        /// Custom FsmStateAction spliced after each SetProperty that writes a
        /// TextMesh's "text". When the state runs, SetProperty writes the original
        /// Finnish source from a global FsmString; this action then immediately
        /// translates the TextMesh's text in place before any subsequent action or
        /// reader sees it.
        ///
        /// Finish behavior mirrors the host SetProperty's everyFrame flag (set by
        /// BuildInjectionAction). One-shot SetProperty: Finish() in OnEnter so the
        /// state's FINISHED event can fire and drive the configured transition.
        /// Per-frame SetProperty: skip
        /// Finish() so OnUpdate keeps re-translating each frame, since SetProperty
        /// keeps overwriting the TextMesh with the Finnish source. The last result is cached per action.
        /// </summary>
        public class TranslateTextMeshAction : HutongGames.PlayMaker.FsmStateAction
        {
            public TextMesh target;
            public TranslationDictionary translations;
            public string label;
            public bool finishOnEnter;
            private string lastSource;
            private string lastResult;
            private int lastRevision;

            public override void OnEnter()
            {
                TranslateNow();
                if (finishOnEnter) Finish();
            }

            public override void OnUpdate()
            {
                TranslateNow();
            }

            private void TranslateNow()
            {
                try
                {
                    if (target == null) return;

                    string source = target.text;
                    if (string.IsNullOrEmpty(source) || translations == null) return;

                    // This action has a fixed target and scope. Cache misses too, so
                    // repeated unknown labels don't scan every pattern every frame.
                    if (source != lastSource || lastRevision != translations.Revision)
                    {
                        translations.TryTranslate(source, null, out lastResult);
                        lastSource = source;
                        lastRevision = translations.Revision;
                    }

                    // PlayMaker can rewrite the same original every frame.
                    if (!string.IsNullOrEmpty(lastResult) && lastResult != source)
                        target.text = lastResult;
                }
                catch (System.Exception ex)
                {
                    CoreConsole.Error($"[FsmGuiTranslator] Erro de tradução ({label}): {ex.Message}");
                }
            }
        }

        /// <summary>
        /// Holds Partname's base local position and the three TextMesh refs whose
        /// line counts drive the multi-line Y offset. Owned by FsmGuiTranslator
        /// and shared across every injected RefreshPartnameLayoutAction so they see a
        /// consistent base position. Replaces the per-frame loop the old
        /// GuiTextMonitor.UpdatePartnameMultilineLayout used to run.
        /// </summary>
        public class PartnameLayoutHelper
        {
            private const string PartnamePath = "GUI/Indicators/Partname";
            private const string InteractionPath = "GUI/Indicators/Interaction";
            private const string SubtitlesPath = "GUI/Indicators/Subtitles";

            // Same magic numbers the old GuiTextMonitor used; preserving the existing
            // tuned offsets keeps the visual behavior identical for translated text.
            private const float SingleLineOffset = 0f;
            private const float TwoLineOffset = 0.74f;
            private const float PerExtraLineStep = 0.50f;
            private const float MaxOffset = 2.24f;

            private TextMesh partnamePrimary;
            private TextMesh interactionMesh;
            private TextMesh subtitlesMesh;
            private Vector3 partnameBaseLocalPosition;
            private Vector3 targetPosition;
            private int lastMaxLines;
            private LineCount partnameLines, interactionLines, subtitleLines;

            internal LateUpdateHandler Driver;

            internal void RequestRefresh()
            {
                if (Driver != null)
                    Driver.RequestLayout(this);
                else
                    RefreshSafely();
            }

            internal void RefreshSafely()
            {
                try
                {
                    Refresh();
                }
                catch (System.Exception ex)
                {
                    CoreConsole.Error($"[FsmGuiTranslator] Erro ao atualizar layout: {ex.Message}");
                }
            }

            public void Refresh()
            {
                if (partnamePrimary == null)
                {
                    partnamePrimary = ResolveTextMesh(PartnamePath);
                    if (partnamePrimary == null) return;
                    partnameBaseLocalPosition = partnamePrimary.transform.localPosition;
                    lastMaxLines = 0;
                }
                if (interactionMesh == null)
                    interactionMesh = ResolveTextMesh(InteractionPath);
                if (subtitlesMesh == null)
                    subtitlesMesh = ResolveTextMesh(SubtitlesPath);

                Transform t = partnamePrimary.transform;
                int maxLines = System.Math.Max(partnameLines.Read(partnamePrimary),
                    System.Math.Max(interactionLines.Read(interactionMesh), subtitleLines.Read(subtitlesMesh)));

                if (maxLines != lastMaxLines)
                {
                    lastMaxLines = maxLines;
                    targetPosition = partnameBaseLocalPosition;
                    targetPosition.y += maxLines <= 1 ? SingleLineOffset
                        : System.Math.Min(MaxOffset, TwoLineOffset + (maxLines - 2) * PerExtraLineStep);
                }

                // Restore the offset even if the game moved the parent without changing text.
                if (t.localPosition != targetPosition)
                    t.localPosition = targetPosition;
            }

            public void Reset()
            {
                // F8 can run while the offset is visible. Don't capture it as the new baseline.
                if (partnamePrimary != null && lastMaxLines > 1 && partnamePrimary.transform.localPosition == targetPosition)
                    partnamePrimary.transform.localPosition = partnameBaseLocalPosition;
                Driver = null;
                partnamePrimary = null;
                interactionMesh = null;
                subtitlesMesh = null;
                lastMaxLines = 0;
                partnameLines = interactionLines = subtitleLines = default(LineCount);
            }

            private static TextMesh ResolveTextMesh(string path)
            {
                GameObject go = LocalizationUtils.FindGameObjectIncludingInactive(path);
                return go != null ? go.GetComponent<TextMesh>() : null;
            }

            private struct LineCount
            {
                private string previous;
                private int lines;

                public int Read(TextMesh mesh)
                {
                    if (mesh == null || !mesh.gameObject.activeInHierarchy) return 1;
                    string text = mesh.text;
                    if (string.IsNullOrEmpty(text)) return 1;
                    if (text == previous) return lines;

                    previous = text;
                    lines = 1;
                    for (int i = 0; i < text.Length; i++)
                        if (text[i] == '\n') lines++;
                    return lines;
                }
            }
        }

        /// <summary>
        /// Coalesce both states after PlayMaker and audio have written the HUD.
        /// The exit request also restores the offset when a label disappears.
        /// </summary>
        public class RefreshPartnameLayoutAction : HutongGames.PlayMaker.FsmStateAction
        {
            public PartnameLayoutHelper helper;

            public override void OnEnter() => helper?.RequestRefresh();
            public override void OnUpdate() => helper?.RequestRefresh();
            public override void OnExit() => helper?.RequestRefresh();
        }
    }
}
