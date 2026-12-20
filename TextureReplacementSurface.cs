using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using Ionic.Zip;
using UnityEngine;
using UnityEngine.UI;
using UnityStandardAssets.ImageEffects;

namespace MWC_Localization_Core
{
    public sealed class TextureReplacementSurface : ITranslationSurface
    {
        private const string MainMenuSceneName = "MainMenu";
        private const string GameSceneName = "GAME";
        private const string TextureFolderName = "texture";
        private const string DriversLicenceTextureName = "drivers_lincence";
        private const string SharedTitleTextureName = "title";
        private const string PokerMachinePath = "PERAPORTTI/Building/LOD100/VideoPoker/GameLogic/Rami-Pokeri";
        private const string RallyRegistrationObjectPath = "RallyRegistration";
        private const string RallyRegistrationFsmName = "Setup";
        private const string RallyRegistrationStateName = "Init";
        private const string RallyCoverMaterialName = "cover 1";
        private const string RallyCoverReplacementTextureName = "rally_registercard";
        private const string RallyCardTextureSuffix = "card";
        private const int ModTextureDelayFrames = 1;

        private static readonly string[] TexturePropertyNames = new string[]
        {
            "_MainTex",
            "_MetallicGlossMap",
            "_BumpMap",
            "_EmissionMap",
            "_DetailMask",
            "_DetailAlbedoMap",
            "_DetailNormalMap",
            "_SpecGlossMap",
            "_Detail",
            "_DecalTex",
        };

        private static readonly string[] IgnoredShaderPrefixes = new string[]
        {
            "Hidden",
            "Particles",
        };

        private sealed class MaterialTextureBackup
        {
            public readonly string PropertyName;
            public readonly Texture OriginalTexture;

            public MaterialTextureBackup(string propertyName, Texture originalTexture)
            {
                PropertyName = propertyName;
                OriginalTexture = originalTexture;
            }
        }

        private readonly Dictionary<string, Texture2D> replacementTextures =
            new Dictionary<string, Texture2D>(StringComparer.OrdinalIgnoreCase);

        private readonly Dictionary<Material, List<MaterialTextureBackup>> originalMaterialTextures =
            new Dictionary<Material, List<MaterialTextureBackup>>();

        private readonly Dictionary<ScreenOverlay, Texture2D> originalOverlayTextures =
            new Dictionary<ScreenOverlay, Texture2D>();

        private readonly Dictionary<Image, Sprite> originalImageSprites =
            new Dictionary<Image, Sprite>();

        private readonly Dictionary<Sprite, Sprite> replacementSprites =
            new Dictionary<Sprite, Sprite>();

        private readonly HashSet<Sprite> replacementSpriteSet =
            new HashSet<Sprite>();

        private readonly HashSet<string> sceneTextureKeys =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        private readonly HashSet<string> matchedTextureNames =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        private static readonly FieldInfo serializedObjectParamsField = FsmUtils.GetField(typeof(ActionData), "unityObjectParams");
        private static readonly FieldInfo serializedFsmObjectParamsField = FsmUtils.GetField(typeof(ActionData), "fsmObjectParams");
        private static readonly FieldInfo serializedFsmVarParamsField = FsmUtils.GetField(typeof(ActionData), "fsmVarParams");
        private static readonly FieldInfo serializedPropertyParamsField = FsmUtils.GetField(typeof(ActionData), "fsmPropertyParams");
        private static readonly Dictionary<Type, FieldInfo[]> textureActionFields = new Dictionary<Type, FieldInfo[]>();

        private readonly List<Action> restoreTextureReferences = new List<Action>();
        private readonly HashSet<object> visitedTextureParameters = new HashSet<object>();

        private readonly Func<bool> getLoadTextureMods;
        private readonly Func<bool> isEnabled;
        // If replacement was off at PreLoad, F8 may enable it after other mods
        // have loaded. Only accept texture instances from before those mods.
        private HashSet<int> originalTextureIds;
        private Material[] capturedMaterials;
        private ScreenOverlay[] capturedOverlays;
        private Image[] capturedImages;
        private GUITexture[] capturedGuiTextures;
        private PlayMakerFSM[] capturedFsms;
        private PlayMakerArrayListProxy[] capturedArrayLists;
        private string textureFolder;
        private string loadedSceneName;
        private bool hasApplied;
        private bool hasLoadedReplacementTextures;
        private PlayMakerFSM rallyHookedFsm;
        private GameObject hookedPokerMachine;
        private bool pendingModTextureApply;
        private int modTextureDelayFramesRemaining;

        public TextureReplacementSurface()
            : this(null, null)
        {
        }

        public TextureReplacementSurface(Func<bool> getLoadTextureMods, Func<bool> isEnabled)
        {
            this.getLoadTextureMods = getLoadTextureMods;
            this.isEnabled = isEnabled;
        }

        public string Name { get { return "TextureReplacementSurface"; } }
        public SurfaceCadence Cadence { get { return ShouldLoadTextureMods() ? SurfaceCadence.PerFrame : SurfaceCadence.OncePerScene; } }
        public bool IsComplete { get { return hasApplied; } }

        public void Initialize(TranslationContext ctx)
        {
            textureFolder = ctx != null && !string.IsNullOrEmpty(ctx.AssetsFolder)
                ? Path.Combine(ctx.AssetsFolder, TextureFolderName)
                : null;
        }

        public int InitialPass()
        {
            string sceneName = Application.loadedLevelName;
            if (!ShouldApplyInScene(sceneName) || hasApplied || pendingModTextureApply)
                return 0;

            if (isEnabled != null && !isEnabled())
            {
                hasApplied = true;
                return 0;
            }

            EnsureReplacementTexturesLoaded(sceneName);
            if (sceneName == GameSceneName && ShouldLoadTextureMods())
            {
                if (replacementTextures.Count == 0 || sceneTextureKeys.Count == 0)
                {
                    hasApplied = true;
                    return 0;
                }

                pendingModTextureApply = true;
                modTextureDelayFramesRemaining = ModTextureDelayFrames;
                return 0;
            }

            return ApplyLoadedTextures();
        }

        private int ApplyLoadedTextures()
        {
            if (hasApplied)
                return 0;

            int applied = 0;
            applied += ApplyMaterialTextures();
            applied += ApplyCameraOverlays();
            applied += ApplyImageSprites();
            if (loadedSceneName == GameSceneName && sceneTextureKeys.Any(name => name.StartsWith("Pokeri-", StringComparison.OrdinalIgnoreCase)))
                InstallPokerTextureHooks();
            if (sceneTextureKeys.Contains(RallyCoverReplacementTextureName))
                applied += InstallRallyRefreshHook(loadedSceneName);

            pendingModTextureApply = false;
            hasApplied = true;
            if (loadedSceneName == MainMenuSceneName)
                LogTextureSummary();
            return applied;
        }

        // GUI and PlayMaker references become available later than scene materials.
        internal int ApplyDynamicTextures()
        {
            if (!hasApplied || loadedSceneName != GameSceneName || sceneTextureKeys.Count == 0)
                return 0;

            int applied = ApplyGuiTextures();
            applied += ApplyPlayMakerTextureReferences();
            LogTextureSummary();
            return applied;
        }

        public int MonitorTick(float deltaTime)
        {
            if (!pendingModTextureApply)
                return 0;

            if (Application.loadedLevelName != GameSceneName)
            {
                pendingModTextureApply = false;
                hasApplied = true;
                return 0;
            }

            if (modTextureDelayFramesRemaining > 0)
            {
                modTextureDelayFramesRemaining--;
                return 0;
            }

            int applied = ApplyLoadedTextures();
            return applied + ApplyDynamicTextures();
        }

        public void Reset()
        {
            RestorePlayMakerTextureReferences();
            PruneDestroyedBackups();
            ResetRuntimeState();
        }

        public void ClearTranslations()
        {
            RestoreOriginalImageSprites();
            RestoreOriginalTextures();
            DestroyReplacementSprites();
            DestroyReplacementTextures();
            replacementTextures.Clear();
        }

        internal void CaptureTextureTargetsBeforeMods()
        {
            ClearCapturedTextureTargets();
            if (ShouldLoadTextureMods()) return;

            if ((isEnabled != null && !isEnabled()) || !HasTexturePacks())
            {
                // Remember identities for F8 without keeping unused textures alive.
                originalTextureIds = new HashSet<int>();
                foreach (Texture texture in Resources.FindObjectsOfTypeAll<Texture>())
                    if (texture != null) originalTextureIds.Add(texture.GetInstanceID());
                return;
            }

            CaptureTextureTargets();
        }

        private bool HasTexturePacks()
        {
            return !string.IsNullOrEmpty(textureFolder) && Directory.Exists(textureFolder)
                && Directory.GetFiles(textureFolder, "*.zip", SearchOption.TopDirectoryOnly).Length != 0;
        }

        private bool IsGameTexture(Texture source)
        {
            return originalTextureIds == null || loadedSceneName != GameSceneName
                || ShouldLoadTextureMods() || (source != null && originalTextureIds.Contains(source.GetInstanceID()));
        }

        private void ResetRuntimeState()
        {
            loadedSceneName = null;
            hasApplied = false;
            hasLoadedReplacementTextures = false;
            pendingModTextureApply = false;
            modTextureDelayFramesRemaining = 0;
            sceneTextureKeys.Clear();
            matchedTextureNames.Clear();
        }

        private void CaptureTextureTargets()
        {
            capturedMaterials = Resources.FindObjectsOfTypeAll<Material>();
            capturedOverlays = Resources.FindObjectsOfTypeAll<ScreenOverlay>();
            capturedImages = Resources.FindObjectsOfTypeAll<Image>();
            capturedGuiTextures = Resources.FindObjectsOfTypeAll<GUITexture>();
            capturedFsms = Resources.FindObjectsOfTypeAll<PlayMakerFSM>();
            capturedArrayLists = Resources.FindObjectsOfTypeAll<PlayMakerArrayListProxy>();
        }

        private void ClearCapturedTextureTargets()
        {
            originalTextureIds = null;
            capturedMaterials = null;
            capturedOverlays = null;
            capturedImages = null;
            capturedGuiTextures = null;
            capturedFsms = null;
            capturedArrayLists = null;
        }

        private Material[] GetMaterialTargets()
        {
            if (loadedSceneName == GameSceneName && !ShouldLoadTextureMods() && capturedMaterials != null)
                return capturedMaterials;

            return Resources.FindObjectsOfTypeAll<Material>();
        }

        private ScreenOverlay[] GetOverlayTargets()
        {
            if (loadedSceneName == GameSceneName && !ShouldLoadTextureMods() && capturedOverlays != null)
                return capturedOverlays;

            return Resources.FindObjectsOfTypeAll<ScreenOverlay>();
        }

        private Image[] GetImageTargets()
        {
            if (loadedSceneName == GameSceneName && !ShouldLoadTextureMods() && capturedImages != null)
                return capturedImages;

            return Resources.FindObjectsOfTypeAll<Image>();
        }

        private bool ShouldLoadTextureMods()
        {
            return getLoadTextureMods != null && getLoadTextureMods();
        }

        private void EnsureReplacementTexturesLoaded(string sceneName)
        {
            if (hasLoadedReplacementTextures && loadedSceneName == sceneName)
                return;

            LoadReplacementTextures(sceneName);
        }

        private void LoadReplacementTextures(string sceneName)
        {
            sceneTextureKeys.Clear();
            matchedTextureNames.Clear();

            loadedSceneName = sceneName;
            hasLoadedReplacementTextures = true;

            if (string.IsNullOrEmpty(textureFolder) || !Directory.Exists(textureFolder))
                return;

            string[] zipFiles = Directory.GetFiles(textureFolder, "*.zip", SearchOption.TopDirectoryOnly);
            for (int i = 0; i < zipFiles.Length; i++)
                LoadTexturesFromZip(zipFiles[i], sceneName);
        }

        private void LoadTexturesFromZip(string zipFile, string sceneName)
        {
            try
            {
                if (!ZipFile.IsZipFile(zipFile))
                {
                    CoreConsole.Warning($"[{Name}] ZIP de texturas inválido: {zipFile}");
                    return;
                }

                using (ZipFile zip = ZipFile.Read(zipFile))
                {
                    foreach (ZipEntry entry in zip)
                    {
                        if (entry == null || entry.IsDirectory || !IsPngPath(entry.FileName))
                            continue;

                        string textureName = Path.GetFileNameWithoutExtension(NormalizeZipPath(entry.FileName));
                        if (string.IsNullOrEmpty(textureName) || !ShouldLoadTextureInScene(textureName, sceneName))
                            continue;

                        if (replacementTextures.TryGetValue(textureName, out Texture2D cached) && !IsUnityObjectNull(cached))
                        {
                            sceneTextureKeys.Add(textureName);
                            continue;
                        }

                        // A correctly sized buffer avoids the stream growth and
                        // second full PNG allocation made by ToArray().
                        int capacity = entry.UncompressedSize > 0 && entry.UncompressedSize <= 16 * 1024 * 1024
                            ? (int)entry.UncompressedSize : 0;
                        byte[] bytes;
                        using (MemoryStream stream = new MemoryStream(capacity))
                        {
                            entry.Extract(stream);
                            bytes = stream.Length == stream.Capacity ? stream.GetBuffer() : stream.ToArray();
                        }

                        Texture2D texture = LoadPng(bytes, textureName, zipFile + "::" + entry.FileName);
                        if (!IsUnityObjectNull(texture))
                        {
                            replacementTextures[textureName] = texture;
                            sceneTextureKeys.Add(textureName);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                CoreConsole.Warning($"[{Name}] Falha ao ler ZIP de texturas '{zipFile}': {ex.Message}");
            }
        }

        private static Texture2D LoadPng(byte[] bytes, string textureName, string displayName)
        {
            if (bytes == null || bytes.Length == 0)
            {
                CoreConsole.Warning($"[TextureReplacementSurface] Dados PNG vazios: {displayName}");
                return null;
            }

            try
            {
                Texture2D texture = new Texture2D(2, 2, TextureFormat.ARGB32, true);
                if (!texture.LoadImage(bytes))
                {
                    UnityEngine.Object.Destroy(texture);
                    CoreConsole.Warning($"[TextureReplacementSurface] Falha ao decodificar PNG: {displayName}");
                    return null;
                }

                texture.name = textureName;
                texture.Apply(true, true);
                return texture;
            }
            catch (Exception ex)
            {
                CoreConsole.Warning($"[TextureReplacementSurface] Falha ao carregar PNG '{displayName}': {ex.Message}");
                return null;
            }
        }

        private int ApplyMaterialTextures()
        {
            if (replacementTextures.Count == 0 || sceneTextureKeys.Count == 0)
                return 0;

            Material[] materials = GetMaterialTargets();
            if (materials == null || materials.Length == 0)
                return 0;

            int applied = 0;
            for (int i = 0; i < materials.Length; i++)
            {
                Material material = materials[i];
                if (ShouldSkipMaterial(material))
                    continue;

                for (int j = 0; j < TexturePropertyNames.Length; j++)
                    applied += ApplyMaterialProperty(material, TexturePropertyNames[j], null);
            }

            return applied;
        }

        private int ApplyMaterialProperty(Material material, string propertyName, string textureKeySuffix)
        {
            try
            {
                if (!material.HasProperty(propertyName))
                    return 0;

                Texture currentTexture = material.GetTexture(propertyName);
                if (IsUnityObjectNull(currentTexture) || !IsGameTexture(currentTexture))
                    return 0;

                Texture2D replacement;
                string matchedName;
                if (!TryGetRallyCoverReplacement(material, propertyName, currentTexture, out replacement, out matchedName)
                    && !TryGetReplacementTexture(currentTexture, textureKeySuffix, out replacement, out matchedName))
                {
                    return 0;
                }

                if (IsUnityObjectNull(replacement))
                    return 0;

                if (ReferenceEquals(currentTexture, replacement))
                {
                    matchedTextureNames.Add(matchedName);
                    return 0;
                }

                BackupOriginalMaterialTexture(material, propertyName, currentTexture);
                CopyTextureSettings(currentTexture, replacement);
                material.SetTexture(propertyName, replacement);
                matchedTextureNames.Add(matchedName);

                return 1;
            }
            catch (Exception ex)
            {
                CoreConsole.Warning($"[{Name}] Pulou material '{material.name}' durante substituição de textura: {ex.Message}");
                return 0;
            }
        }

        private int ApplyGuiTextures()
        {
            GUITexture[] guiTextures = !ShouldLoadTextureMods() && capturedGuiTextures != null
                ? capturedGuiTextures
                : Resources.FindObjectsOfTypeAll<GUITexture>();
            int applied = 0;
            foreach (GUITexture gui in guiTextures)
            {
                if (gui != null)
                    applied += ApplyTextureReference(gui.texture, () => gui != null ? gui.texture : null,
                        replacement => gui.texture = replacement);
            }
            return applied;
        }

        private int ApplyPlayMakerTextureReferences()
        {
            bool useCapturedTargets = !ShouldLoadTextureMods();
            PlayMakerFSM[] fsms = useCapturedTargets && capturedFsms != null
                ? capturedFsms
                : Resources.FindObjectsOfTypeAll<PlayMakerFSM>();
            PlayMakerArrayListProxy[] lists = useCapturedTargets && capturedArrayLists != null
                ? capturedArrayLists
                : Resources.FindObjectsOfTypeAll<PlayMakerArrayListProxy>();
            int applied = ApplyFsmTextureVariables(FsmVariables.GlobalVariables);

            foreach (PlayMakerFSM fsm in fsms)
            {
                if (fsm == null || fsm.Fsm == null)
                    continue;

                applied += ApplyFsmTextureVariables(fsm.FsmVariables);
                FsmState[] states = fsm.FsmStates;
                if (states == null)
                    continue;

                foreach (FsmState state in states)
                {
                    if (state == null)
                        continue;

                    // Reading Actions on a state with no FSM owner asks PlayMaker to
                    // instantiate unbound actions. For those states, use only the data
                    // PlayMaker will read when it initializes the state itself.
                    ActionData data = state.ActionData;
                    IList objects = data == null ? null : serializedObjectParamsField?.GetValue(data) as IList;
                    IList fsmObjects = data == null ? null : serializedFsmObjectParamsField?.GetValue(data) as IList;
                    IList fsmVars = data == null ? null : serializedFsmVarParamsField?.GetValue(data) as IList;
                    IList properties = data == null ? null : serializedPropertyParamsField?.GetValue(data) as IList;
                    if (state.IsInitialized && (state.ActionsLoaded || ContainsTextureTarget(objects)
                        || ContainsTextureTarget(fsmObjects) || ContainsTextureTarget(fsmVars)
                        || ContainsTextureTarget(properties)))
                    {
                        FsmStateAction[] actions = state.Actions;
                        if (actions != null)
                        {
                            foreach (FsmStateAction action in actions)
                                applied += ApplyLoadedActionTextureReferences(action);
                        }
                    }

                    applied += ApplyTextureList(objects) + ApplyTextureList(fsmObjects)
                        + ApplyTextureList(fsmVars) + ApplyTextureList(properties);
                }
            }

            foreach (PlayMakerArrayListProxy proxy in lists)
            {
                if (proxy == null)
                    continue;

                applied += ApplyTextureList(proxy.preFillTextureList);
                applied += ApplyTextureList(proxy.preFillObjectList);
                applied += ApplyTextureList(proxy._arrayList);
            }

            visitedTextureParameters.Clear();
            return applied;
        }

        private int ApplyFsmTextureVariables(FsmVariables variables)
        {
            if (variables == null)
                return 0;

            return ApplyTextureList(variables.TextureVariables) + ApplyTextureList(variables.ObjectVariables);
        }

        private int ApplyLoadedActionTextureReferences(FsmStateAction action)
        {
            if (action == null)
                return 0;

            Type actionType = action.GetType();
            if (!textureActionFields.TryGetValue(actionType, out FieldInfo[] fields))
            {
                fields = FsmUtils.GetFields(actionType).Where(field => !field.IsInitOnly && IsTextureParameterType(
                    field.FieldType.IsArray ? field.FieldType.GetElementType() : field.FieldType)).ToArray();
                textureActionFields.Add(actionType, fields);
            }

            int applied = 0;
            foreach (FieldInfo field in fields)
            {
                object value = field.GetValue(action);
                if (value is IList list)
                    applied += ApplyTextureList(list);
                else if (value is Texture texture)
                    applied += ApplyTextureReference(texture, () => field.GetValue(action), replacement => field.SetValue(action, replacement));
                else
                    applied += ApplyTextureParameter(value);
            }
            return applied;
        }

        private static bool IsTextureParameterType(Type type)
        {
            return typeof(Texture).IsAssignableFrom(type)
                || typeof(FsmObject).IsAssignableFrom(type)
                || type == typeof(FsmVar)
                || type == typeof(FsmProperty);
        }

        private bool ContainsTextureTarget(IList list)
        {
            if (list == null)
                return false;

            foreach (object parameter in list)
            {
                Texture texture = parameter as Texture;
                if (parameter is FsmObject fsmObject)
                    texture = fsmObject.Value as Texture;
                else if (parameter is FsmVar variable)
                    texture = variable.objectReference as Texture;
                else if (parameter is FsmProperty property)
                {
                    if (HasTextureTarget(property.TextureParameter?.Value))
                        return true;
                    texture = property.ObjectParameter?.Value as Texture;
                }

                if (HasTextureTarget(texture))
                    return true;
            }
            return false;
        }

        private bool HasTextureTarget(Texture texture)
        {
            return texture != null && TryGetReplacementTexture(texture, null, out Texture2D replacement, out _)
                && replacement != null && !ReferenceEquals(texture, replacement);
        }

        private int ApplyTextureList(IList list)
        {
            if (list == null || list.IsReadOnly || !visitedTextureParameters.Add(list))
                return 0;

            int applied = 0;
            for (int i = 0; i < list.Count; i++)
            {
                object value = list[i];
                if (value is Texture texture)
                {
                    int index = i;
                    applied += ApplyTextureReference(texture, () => index < list.Count ? list[index] : null,
                        replacement => list[index] = replacement);
                }
                else
                    applied += ApplyTextureParameter(value);
            }
            return applied;
        }

        private int ApplyTextureParameter(object parameter)
        {
            if (parameter is FsmProperty property)
                return ApplyTextureParameter(property.TextureParameter) + ApplyTextureParameter(property.ObjectParameter);

            if (parameter is FsmObject fsmObject && fsmObject.Value is Texture texture
                && visitedTextureParameters.Add(fsmObject))
            {
                return ApplyTextureReference(texture, () => fsmObject.Value, replacement => fsmObject.Value = replacement);
            }

            if (parameter is FsmVar variable && variable.objectReference is Texture objectTexture
                && visitedTextureParameters.Add(variable))
            {
                return ApplyTextureReference(objectTexture, () => variable.objectReference,
                    replacement => variable.objectReference = replacement);
            }

            return 0;
        }

        private int ApplyTextureReference(Texture original, Func<object> getCurrent, Action<Texture> setTexture)
        {
            if (original == null || !TryGetReplacementTexture(original, null, out Texture2D replacement, out string key)
                || replacement == null)
                return 0;

            if (ReferenceEquals(original, replacement))
            {
                matchedTextureNames.Add(key);
                return 0;
            }

            CopyTextureSettings(original, replacement);
            setTexture(replacement);
            restoreTextureReferences.Add(() =>
            {
                // Leave a reference alone if the game changed it since the initial pass.
                if (ReferenceEquals(getCurrent(), replacement))
                    setTexture(original);
            });
            matchedTextureNames.Add(key);
            return 1;
        }

        private void RestorePlayMakerTextureReferences()
        {
            for (int i = restoreTextureReferences.Count - 1; i >= 0; i--)
                restoreTextureReferences[i]();

            restoreTextureReferences.Clear();
            visitedTextureParameters.Clear();
        }

        private void InstallPokerTextureHooks()
        {
            GameObject machine = LocalizationUtils.FindGameObjectIncludingInactive(PokerMachinePath);
            if (machine == null || machine == hookedPokerMachine)
                return;

            foreach (PlayMakerFSM fsm in machine.GetComponentsInChildren<PlayMakerFSM>(true))
            {
                if (fsm.gameObject != machine && fsm.name != "Pokeri-Game" && fsm.name != "Pokeri-MainMenu")
                    continue;
                if (fsm.Fsm == null || fsm.FsmStates == null)
                    continue;
                if (!fsm.Fsm.Initialized)
                    fsm.Fsm.Init(fsm);

                foreach (FsmState state in fsm.FsmStates)
                {
                    FsmStateAction[] actions = state.Actions;
                    // Insert after each screen change, working backwards to keep the original indices.
                    for (int i = actions.Length - 1; i >= 0; i--)
                    {
                        SetMaterialTexture change = actions[i] as SetMaterialTexture;
                        Texture screen = change?.texture?.Value;
                        Material material = change?.material?.Value;
                        if (material == null || screen == null || !screen.name.StartsWith("Pokeri-", StringComparison.OrdinalIgnoreCase))
                            continue;

                        int after = i + 1 == actions.Length ? -1 : i + 1;
                        MSCLoader.PlayMakerExtensions.FsmInject(fsm, state.Name,
                            (Action)delegate { ApplyMaterialProperty(material, "_MainTex", null); }, false, after, false);
                    }
                }
            }
            hookedPokerMachine = machine;
        }

        private int ApplyCameraOverlays()
        {
            if (replacementTextures.Count == 0 || sceneTextureKeys.Count == 0)
                return 0;

            ScreenOverlay[] overlays = GetOverlayTargets();
            if (overlays == null || overlays.Length == 0)
                return 0;

            int applied = 0;
            for (int i = 0; i < overlays.Length; i++)
            {
                ScreenOverlay overlay = overlays[i];
                if (IsUnityObjectNull(overlay) || IsUnityObjectNull(overlay.texture))
                    continue;

                Texture2D replacement;
                string matchedName;
                if (!TryGetReplacementTexture(overlay.texture, null, out replacement, out matchedName) || IsUnityObjectNull(replacement))
                    continue;

                if (ReferenceEquals(overlay.texture, replacement))
                {
                    matchedTextureNames.Add(matchedName);
                    continue;
                }

                if (!originalOverlayTextures.ContainsKey(overlay))
                    originalOverlayTextures.Add(overlay, overlay.texture);

                CopyTextureSettings(overlay.texture, replacement);
                overlay.texture = replacement;
                matchedTextureNames.Add(matchedName);
                applied++;
            }

            return applied;
        }

        private int ApplyImageSprites()
        {
            if (replacementTextures.Count == 0 || sceneTextureKeys.Count == 0)
                return 0;

            Image[] images = GetImageTargets();
            if (images == null || images.Length == 0)
                return 0;

            int applied = 0;
            for (int i = 0; i < images.Length; i++)
            {
                Image image = images[i];
                if (IsUnityObjectNull(image))
                    continue;

                try
                {
                    Sprite currentSprite = image.sprite;
                    if (IsUnityObjectNull(currentSprite) || IsReplacementSprite(currentSprite))
                        continue;

                    Texture2D replacementTexture;
                    string matchedName;
                    if (!TryGetReplacementTextureForSprite(currentSprite, out replacementTexture, out matchedName)
                        || IsUnityObjectNull(replacementTexture))
                    {
                        continue;
                    }

                    if (!originalImageSprites.ContainsKey(image))
                        originalImageSprites.Add(image, currentSprite);

                    CopyTextureSettings(currentSprite.texture, replacementTexture);
                    Sprite replacementSprite = GetReplacementSprite(currentSprite, replacementTexture);
                    if (IsUnityObjectNull(replacementSprite))
                        continue;

                    image.sprite = replacementSprite;
                    matchedTextureNames.Add(matchedName);
                    applied++;
                }
                catch (Exception ex)
                {
                    CoreConsole.Warning($"[{Name}] Pulou UI Image durante substituição de textura: {ex.Message}");
                }
            }

            return applied;
        }

        private int InstallRallyRefreshHook(string sceneName)
        {
            if (sceneName != GameSceneName || replacementTextures.Count == 0 || sceneTextureKeys.Count == 0)
                return 0;

            GameObject go = FindGameObject(RallyRegistrationObjectPath);
            if (IsUnityObjectNull(go))
                return 0;

            PlayMakerFSM fsm = FindFsmByName(go, RallyRegistrationFsmName);
            if (IsUnityObjectNull(fsm))
                return 0;

            if (ReferenceEquals(fsm, rallyHookedFsm))
                return ApplyTexturesOnObject(go, RallyCardTextureSuffix);

            if (!HasState(fsm, RallyRegistrationStateName))
                return 0;

            bool injected = MSCLoader.PlayMakerExtensions.FsmInject(
                go,
                RallyRegistrationFsmName,
                RallyRegistrationStateName,
                (Action)delegate
                {
                    ApplyTexturesOnObject(go, RallyCardTextureSuffix);
                },
                false,
                -1,
                false);

            if (!injected)
                return 0;

            rallyHookedFsm = fsm;
            return ApplyTexturesOnObject(go, RallyCardTextureSuffix);
        }

        private int ApplyTexturesOnObject(GameObject obj, string textureKeySuffix)
        {
            if (IsUnityObjectNull(obj))
                return 0;

            int applied = 0;
            Renderer renderer = obj.GetComponent<Renderer>();
            if (!IsUnityObjectNull(renderer))
                applied += ApplyRendererTextures(renderer, textureKeySuffix);

            Renderer[] childRenderers = obj.GetComponentsInChildren<Renderer>(true);
            if (childRenderers == null)
                return applied;

            for (int i = 0; i < childRenderers.Length; i++)
            {
                Renderer child = childRenderers[i];
                if (IsUnityObjectNull(child) || child == renderer)
                    continue;

                applied += ApplyRendererTextures(child, textureKeySuffix);
            }

            return applied;
        }

        private int ApplyRendererTextures(Renderer renderer, string textureKeySuffix)
        {
            if (IsUnityObjectNull(renderer) || IsUnityObjectNull(renderer.sharedMaterial))
                return 0;

            int applied = 0;
            Material material = renderer.sharedMaterial;
            if (ShouldSkipMaterial(material))
                return 0;

            for (int i = 0; i < TexturePropertyNames.Length; i++)
                applied += ApplyMaterialProperty(material, TexturePropertyNames[i], textureKeySuffix);

            return applied;
        }

        private bool TryGetReplacementTexture(string sourceTextureName, out Texture2D replacement, out string matchedName)
        {
            return TryGetReplacementTexture(sourceTextureName, null, out replacement, out matchedName);
        }

        private bool TryGetReplacementTexture(Texture source, string suffix, out Texture2D replacement, out string matchedName)
        {
            replacement = null;
            matchedName = null;
            if (source == null || !IsGameTexture(source))
                return false;

            // Multiple exported textures share the runtime name "title". Ignore the
            // exporter's numeric suffix and use dimensions to select the replacement.
            string sourceName = source.name;
            if (string.IsNullOrEmpty(suffix) && IsTitle(sourceName))
                return TryGetTitleBySize(source, out replacement, out matchedName);

            return TryGetReplacementTexture(sourceName, suffix, out replacement, out matchedName);
        }

        private static bool IsTitle(string name)
        {
            return string.Equals(GetTextureExportBaseName(name), SharedTitleTextureName, StringComparison.OrdinalIgnoreCase);
        }

        // Fishgame and Wild Vest share the same asset name. A size mismatch
        // must end the lookup, even when the pack contains a plain title.png.
        private bool TryGetTitleBySize(Texture source, out Texture2D replacement, out string matchedName)
        {
            replacement = null;
            matchedName = null;
            foreach (KeyValuePair<string, Texture2D> entry in replacementTextures)
            {
                Texture2D candidate = entry.Value;
                if (!IsTitle(entry.Key)
                    || candidate == null
                    || candidate.width != source.width
                    || candidate.height != source.height)
                    continue;

                replacement = candidate;
                matchedName = entry.Key;
                return true;
            }

            return false;
        }

        private static string GetTextureExportBaseName(string textureName)
        {
            string normalized = NormalizeTextureName(textureName);
            if (string.IsNullOrEmpty(normalized)) return normalized;
            int suffixStart = normalized.LastIndexOf(" #", StringComparison.Ordinal);
            if (suffixStart <= 0 || suffixStart + 2 >= normalized.Length)
                return normalized;

            for (int i = suffixStart + 2; i < normalized.Length; i++)
            {
                if (!char.IsDigit(normalized[i]))
                    return normalized;
            }

            return normalized.Substring(0, suffixStart);
        }

        private bool TryGetReplacementTexture(
            string sourceTextureName,
            string textureKeySuffix,
            out Texture2D replacement,
            out string matchedName)
        {
            replacement = null;
            matchedName = null;

            string textureName = NormalizeTextureName(sourceTextureName);
            if (string.IsNullOrEmpty(textureName))
                return false;

            if (!string.IsNullOrEmpty(textureKeySuffix))
                textureName += textureKeySuffix;

            if (replacementTextures.TryGetValue(textureName, out replacement))
            {
                matchedName = textureName;
                return true;
            }

            return false;
        }

        private bool TryGetReplacementTextureForSprite(Sprite sprite, out Texture2D replacement, out string matchedName)
        {
            replacement = null;
            matchedName = null;

            if (IsUnityObjectNull(sprite))
                return false;

            Texture2D sourceTexture = sprite.texture;
            if (sourceTexture == null || !IsGameTexture(sourceTexture)) return false;
            string spriteName = sprite.name;
            if (IsTitle(sourceTexture.name) || IsTitle(spriteName))
                return TryGetTitleBySize(sourceTexture, out replacement, out matchedName);

            return TryGetReplacementTexture(spriteName, out replacement, out matchedName)
                || TryGetReplacementTexture(sourceTexture.name, out replacement, out matchedName);
        }

        private Sprite GetReplacementSprite(Sprite sourceSprite, Texture2D replacementTexture)
        {
            Sprite replacementSprite;
            if (replacementSprites.TryGetValue(sourceSprite, out replacementSprite) && !IsUnityObjectNull(replacementSprite))
                return replacementSprite;

            Rect sourceRect = sourceSprite.rect;
            Vector2 pivot = new Vector2(0.5f, 0.5f);
            if (sourceRect.width > 0f && sourceRect.height > 0f)
                pivot = new Vector2(sourceSprite.pivot.x / sourceRect.width, sourceSprite.pivot.y / sourceRect.height);

            Rect replacementRect = new Rect(0f, 0f, replacementTexture.width, replacementTexture.height);
            Texture2D sourceTexture = sourceSprite.texture;
            if (!IsUnityObjectNull(sourceTexture)
                && sourceTexture.width == replacementTexture.width
                && sourceTexture.height == replacementTexture.height)
            {
                replacementRect = sourceRect;
            }

            replacementSprite = Sprite.Create(
                replacementTexture,
                replacementRect,
                pivot,
                sourceSprite.pixelsPerUnit,
                0,
                SpriteMeshType.FullRect,
                sourceSprite.border);
            if (IsUnityObjectNull(replacementSprite))
                return null;

            replacementSprite.name = sourceSprite.name;
            replacementSprites[sourceSprite] = replacementSprite;
            replacementSpriteSet.Add(replacementSprite);
            return replacementSprite;
        }

        private bool TryGetRallyCoverReplacement(
            Material material,
            string propertyName,
            Texture currentTexture,
            out Texture2D replacement,
            out string matchedName)
        {
            replacement = null;
            matchedName = null;

            if (propertyName != "_MainTex")
                return false;
            if (IsUnityObjectNull(material) || IsUnityObjectNull(currentTexture))
                return false;
            if (NormalizeTextureName(material.name) != RallyCoverMaterialName)
                return false;
            if (!replacementTextures.TryGetValue(RallyCoverReplacementTextureName, out replacement))
                return false;

            matchedName = RallyCoverReplacementTextureName;
            return true;
        }

        private void BackupOriginalMaterialTexture(Material material, string propertyName, Texture originalTexture)
        {
            List<MaterialTextureBackup> backups;
            if (!originalMaterialTextures.TryGetValue(material, out backups))
            {
                backups = new List<MaterialTextureBackup>();
                originalMaterialTextures.Add(material, backups);
            }

            for (int i = 0; i < backups.Count; i++)
            {
                if (backups[i].PropertyName == propertyName)
                    return;
            }

            backups.Add(new MaterialTextureBackup(propertyName, originalTexture));
        }

        private void RestoreOriginalTextures()
        {
            foreach (KeyValuePair<Material, List<MaterialTextureBackup>> pair in originalMaterialTextures)
            {
                Material material = pair.Key;
                if (IsUnityObjectNull(material))
                    continue;

                List<MaterialTextureBackup> backups = pair.Value;
                for (int i = 0; i < backups.Count; i++)
                {
                    MaterialTextureBackup backup = backups[i];
                    try
                    {
                        if (material.HasProperty(backup.PropertyName))
                            material.SetTexture(backup.PropertyName, backup.OriginalTexture);
                    }
                    catch (Exception ex)
                    {
                        CoreConsole.Warning($"[{Name}] Pulou restauração de textura em '{material.name}': {ex.Message}");
                    }
                }
            }

            originalMaterialTextures.Clear();

            foreach (KeyValuePair<ScreenOverlay, Texture2D> pair in originalOverlayTextures)
            {
                ScreenOverlay overlay = pair.Key;
                if (IsUnityObjectNull(overlay))
                    continue;

                overlay.texture = pair.Value;
            }

            originalOverlayTextures.Clear();
        }

        private void PruneDestroyedBackups()
        {
            List<Material> deadMaterials = new List<Material>();
            foreach (Material material in originalMaterialTextures.Keys)
            {
                if (IsUnityObjectNull(material))
                    deadMaterials.Add(material);
            }
            for (int i = 0; i < deadMaterials.Count; i++)
                originalMaterialTextures.Remove(deadMaterials[i]);

            List<ScreenOverlay> deadOverlays = new List<ScreenOverlay>();
            foreach (ScreenOverlay overlay in originalOverlayTextures.Keys)
            {
                if (IsUnityObjectNull(overlay))
                    deadOverlays.Add(overlay);
            }
            for (int i = 0; i < deadOverlays.Count; i++)
                originalOverlayTextures.Remove(deadOverlays[i]);
        }

        private void RestoreOriginalImageSprites()
        {
            foreach (KeyValuePair<Image, Sprite> pair in originalImageSprites)
            {
                Image image = pair.Key;
                if (IsUnityObjectNull(image))
                    continue;

                try
                {
                    image.sprite = pair.Value;
                }
                catch (Exception ex)
                {
                    CoreConsole.Warning($"[{Name}] Pulou restauração de sprite de UI Image: {ex.Message}");
                }
            }

            originalImageSprites.Clear();
        }

        private void DestroyReplacementSprites()
        {
            foreach (KeyValuePair<Sprite, Sprite> pair in replacementSprites)
            {
                if (IsUnityObjectNull(pair.Value))
                    continue;

                try
                {
                    UnityEngine.Object.Destroy(pair.Value);
                }
                catch
                {
                }
            }

            replacementSprites.Clear();
            replacementSpriteSet.Clear();
        }

        private void DestroyReplacementTextures()
        {
            foreach (KeyValuePair<string, Texture2D> pair in replacementTextures)
            {
                if (IsUnityObjectNull(pair.Value))
                    continue;

                try
                {
                    UnityEngine.Object.Destroy(pair.Value);
                }
                catch
                {
                }
            }
        }

        private static void CopyTextureSettings(Texture source, Texture2D replacement)
        {
            if (IsUnityObjectNull(source) || IsUnityObjectNull(replacement))
                return;

            replacement.wrapMode = source.wrapMode;
            replacement.filterMode = source.filterMode;
            replacement.anisoLevel = source.anisoLevel;
            replacement.mipMapBias = source.mipMapBias;
        }

        private void LogTextureSummary()
        {
            if (sceneTextureKeys.Count == 0 || !CoreConsole.DebugEnabled)
                return;

            int matched = sceneTextureKeys.Count(matchedTextureNames.Contains);
            CoreConsole.Print($"[{Name}] {loadedSceneName}: {sceneTextureKeys.Count} PNG(s) disponíveis, {matched} com alvo identificado durante o carregamento");
            if (matched == sceneTextureKeys.Count)
                return;

            string[] unmatched = sceneTextureKeys
                .Where(key => !matchedTextureNames.Contains(key))
                .OrderBy(key => key, StringComparer.OrdinalIgnoreCase)
                .Select(key => key + ".png")
                .ToArray();

            const int batchSize = 10;
            for (int i = 0; i < unmatched.Length; i += batchSize)
            {
                int count = Math.Min(batchSize, unmatched.Length - i);
                CoreConsole.Print($"[{Name}] {loadedSceneName}: sem alvo no passe inicial: {string.Join(", ", unmatched, i, count)}");
            }
        }

        private static bool IsPngPath(string path)
        {
            return !string.IsNullOrEmpty(path)
                && string.Equals(Path.GetExtension(NormalizeZipPath(path)), ".png", StringComparison.OrdinalIgnoreCase);
        }

        private static string NormalizeZipPath(string path)
        {
            return string.IsNullOrEmpty(path) ? path : path.Replace('/', Path.DirectorySeparatorChar);
        }

        private static bool ShouldApplyInScene(string sceneName)
        {
            return sceneName == MainMenuSceneName || sceneName == GameSceneName;
        }

        private static bool ShouldLoadTextureInScene(string textureName, string sceneName)
        {
            bool isMenuOnlyTexture = IsMenuOnlyTexture(textureName);
            if (sceneName == MainMenuSceneName)
                return isMenuOnlyTexture;

            return !isMenuOnlyTexture;
        }

        private static bool IsMenuOnlyTexture(string textureName)
        {
            return string.Equals(textureName, DriversLicenceTextureName, StringComparison.OrdinalIgnoreCase);
        }

        private static string NormalizeTextureName(string textureName)
        {
            if (string.IsNullOrEmpty(textureName))
                return textureName;

            return textureName.Replace(" (Instance)", string.Empty).Trim();
        }

        private static bool ShouldSkipMaterial(Material material)
        {
            if (IsUnityObjectNull(material))
                return true;

            Shader shader = material.shader;
            if (IsUnityObjectNull(shader))
                return true;

            string shaderName = shader.name;
            if (string.IsNullOrEmpty(shaderName))
                return false;

            for (int i = 0; i < IgnoredShaderPrefixes.Length; i++)
            {
                if (shaderName.StartsWith(IgnoredShaderPrefixes[i], StringComparison.Ordinal))
                    return true;
            }

            return false;
        }

        private static GameObject FindGameObject(string path)
        {
            if (string.IsNullOrEmpty(path))
                return null;

            GameObject found = GameObject.Find(path);
            if (!IsUnityObjectNull(found))
                return found;

            string leafName = path.Substring(path.LastIndexOf('/') + 1);
            bool exactPathRequired = path.IndexOf('/') >= 0;
            Transform[] all = Resources.FindObjectsOfTypeAll<Transform>();
            for (int i = 0; i < all.Length; i++)
            {
                Transform t = all[i];
                if (t == null || t.name != leafName)
                    continue;

                if (!exactPathRequired)
                    return t.gameObject;

                if (LocalizationUtils.GetGameObjectPath(t.gameObject) == path)
                    return t.gameObject;
            }

            return null;
        }

        private static PlayMakerFSM FindFsmByName(GameObject go, string fsmName)
        {
            if (IsUnityObjectNull(go))
                return null;

            PlayMakerFSM[] fsms = go.GetComponents<PlayMakerFSM>();
            for (int i = 0; i < fsms.Length; i++)
            {
                PlayMakerFSM fsm = fsms[i];
                if (!IsUnityObjectNull(fsm) && FsmUtils.GetFsmName(fsm) == fsmName)
                    return fsm;
            }

            return null;
        }

        private static bool HasState(PlayMakerFSM fsm, string stateName)
        {
            if (IsUnityObjectNull(fsm) || fsm.FsmStates == null)
                return false;

            HutongGames.PlayMaker.FsmState[] states = fsm.FsmStates;
            for (int i = 0; i < states.Length; i++)
            {
                if (states[i] != null && states[i].Name == stateName)
                    return true;
            }

            return false;
        }

        private static bool IsUnityObjectNull(UnityEngine.Object obj)
        {
            return ReferenceEquals(obj, null) || obj == null;
        }

        private bool IsReplacementSprite(Sprite sprite)
        {
            return !IsUnityObjectNull(sprite) && replacementSpriteSet.Contains(sprite);
        }

    }
}
