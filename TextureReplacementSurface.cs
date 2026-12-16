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

namespace MSC_Localization_Core
{
    public sealed class TextureReplacementSurface : ITranslationSurface
    {
        private const string MainMenuSceneName = "MainMenu";
        private const string GameSceneName = "GAME";
        private const string TextureFolderName = "texture";
        private const string DriversLicenceTextureName = "drivers_lincence";
        private const string PokerMachinePath = "Rami-Pokeri";
        private const string RallySheetMainTextureProperty = "_MainTex";
        private const int ModTextureDelayFrames = 1;

        private static readonly string[] RallySheetDynamicTextureNames = new string[]
        {
            "rally_register",
            "rally_register_jr",
        };

        private static readonly string[] RallySheetTriggerPaths = new string[]
        {
            "Sheets/RallyformAmateur/bg",
            "Sheets/RallyformJunior/bg",
        };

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
            ResetRuntimeState();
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
            applied += InstallRallySheetTextureHooks(loadedSceneName);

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
            RestorePlayMakerTextureReferences();
            DestroyReplacementSprites();
            DestroyReplacementTextures();
            replacementTextures.Clear();
            ResetRuntimeState();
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
                    applied += ApplyMaterialProperty(material, TexturePropertyNames[j]);
            }

            return applied;
        }

        internal void ApplyModMainTexture(Material material)
        {
            // The regular material pass finds anything created before the ZIPs load.
            if (loadedSceneName == GameSceneName && material != null && ShouldLoadTextureMods()
                && (isEnabled == null || isEnabled()))
                ApplyMaterialProperty(material, "_MainTex");
        }

        private int ApplyMaterialProperty(Material material, string propertyName)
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
                if (!TryGetReplacementTexture(currentTexture.name, out replacement, out matchedName))
                    return 0;

                if (IsUnityObjectNull(replacement))
                    return 0;

                if (!IsCompatibleTextureReplacement(currentTexture, replacement, matchedName))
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
            return texture != null && IsGameTexture(texture) && TryGetReplacementTexture(texture.name, out Texture2D replacement, out _)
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
            if (original == null || !IsGameTexture(original)
                || !TryGetReplacementTexture(original.name, out Texture2D replacement, out string key)
                || replacement == null || !IsCompatibleTextureReplacement(original, replacement, key))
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
                    for (int i = actions.Length - 1; i >= 0; i--)
                    {
                        SetMaterialTexture change = actions[i] as SetMaterialTexture;
                        Texture screen = change != null && change.texture != null ? change.texture.Value : null;
                        Material material = change != null && change.material != null ? change.material.Value : null;
                        if (material == null || screen == null
                            || !screen.name.StartsWith("Pokeri-", StringComparison.OrdinalIgnoreCase)
                            || !replacementTextures.ContainsKey(screen.name))
                            continue;

                        int after = i + 1 == actions.Length ? -1 : i + 1;
                        MSCLoader.PlayMakerExtensions.FsmInject(
                            fsm,
                            state.Name,
                            (Action)delegate
                            {
                                ApplyMaterialProperty(material, "_MainTex");
                            },
                            false,
                            after,
                            false);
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
                if (!IsGameTexture(overlay.texture)
                    || !TryGetReplacementTexture(overlay.texture.name, out replacement, out matchedName) || IsUnityObjectNull(replacement))
                    continue;

                if (!IsCompatibleTextureReplacement(overlay.texture, replacement, matchedName))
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

                    if (!IsCompatibleTextureReplacement(currentSprite.texture, replacementTexture, matchedName))
                        continue;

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

        private int InstallRallySheetTextureHooks(string sceneName)
        {
            if (sceneName != GameSceneName || !HasRallySheetDynamicTextures())
                return 0;

            int applied = 0;
            for (int i = 0; i < RallySheetTriggerPaths.Length; i++)
            {
                GameObject obj = LocalizationUtils.FindGameObjectIncludingInactive(RallySheetTriggerPaths[i]);
                if (IsUnityObjectNull(obj))
                    continue;

                applied += HookRallySheetFsmTextures(obj);
            }

            return applied;
        }

        private int HookRallySheetFsmTextures(GameObject sheetBackground)
        {
            GameObject sheetRoot = FindRallySheetRoot(sheetBackground);
            if (IsUnityObjectNull(sheetRoot))
                return 0;

            int hooked = 0;
            PlayMakerFSM[] fsms = sheetRoot.GetComponents<PlayMakerFSM>();
            for (int i = 0; i < fsms.Length; i++)
            {
                PlayMakerFSM fsm = fsms[i];
                if (!EnsureFsmInitialized(fsm) || FsmUtils.GetFsmName(fsm) != "Setup")
                    continue;

                HutongGames.PlayMaker.FsmState state = FindFsmState(fsm, "Init");
                if (state == null || state.Actions == null)
                    continue;

                for (int actionIndex = 0; actionIndex < state.Actions.Length; actionIndex++)
                {
                    SetMaterialTexture action = state.Actions[actionIndex] as SetMaterialTexture;
                    if (action == null)
                        continue;

                    if (HookRallySheetTextureAction(action))
                        hooked++;
                }
            }

            if (hooked <= 0)
                return 0;

            return hooked + ApplyRallySheetTextures(sheetRoot.GetComponentsInChildren<Renderer>(true));
        }

        private int ApplyRallySheetTextures(Renderer[] renderers)
        {
            if (renderers == null || renderers.Length == 0)
                return 0;

            int applied = 0;
            for (int i = 0; i < renderers.Length; i++)
            {
                Renderer renderer = renderers[i];
                if (IsUnityObjectNull(renderer))
                    continue;

                Material[] materials = renderer.sharedMaterials;
                if (materials == null)
                    continue;

                for (int j = 0; j < materials.Length; j++)
                {
                    Material material = materials[j];
                    if (ShouldSkipMaterial(material) || !material.HasProperty(RallySheetMainTextureProperty))
                        continue;

                    Texture currentTexture = material.GetTexture(RallySheetMainTextureProperty);
                    if (IsUnityObjectNull(currentTexture) || !IsRallySheetDynamicTexture(currentTexture.name))
                        continue;

                    applied += ApplyMaterialProperty(material, RallySheetMainTextureProperty);
                }
            }

            return applied;
        }

        private static GameObject FindRallySheetRoot(GameObject sheetBackground)
        {
            if (IsUnityObjectNull(sheetBackground))
                return null;

            Transform current = sheetBackground.transform;
            while (current != null && current.parent != null && current.parent.name != "Sheets")
                current = current.parent;

            return current != null ? current.gameObject : sheetBackground;
        }

        private bool HookRallySheetTextureAction(SetMaterialTexture action)
        {
            if (action.texture == null || IsUnityObjectNull(action.texture.Value))
                return false;

            Texture currentTexture = action.texture.Value;
            if (!IsGameTexture(currentTexture) || !IsRallySheetDynamicTexture(currentTexture.name))
                return false;

            if (TryGetReplacementTexture(currentTexture.name, out Texture2D replacement, out string matchedName)
                && ReferenceEquals(currentTexture, replacement))
            {
                matchedTextureNames.Add(matchedName);
                return false;
            }

            return ApplyTextureParameter(action.texture) > 0;
        }

        private static bool EnsureFsmInitialized(PlayMakerFSM fsm)
        {
            if (fsm == null || fsm.Fsm == null)
                return false;
            if (fsm.Fsm.Initialized)
                return fsm.FsmStates != null;

            try
            {
                fsm.Fsm.InitData();
            }
            catch
            {
            }

            return fsm.FsmStates != null;
        }

        private static HutongGames.PlayMaker.FsmState FindFsmState(PlayMakerFSM fsm, string stateName)
        {
            if (fsm == null || fsm.FsmStates == null)
                return null;

            for (int i = 0; i < fsm.FsmStates.Length; i++)
            {
                HutongGames.PlayMaker.FsmState state = fsm.FsmStates[i];
                if (state != null && state.Name == stateName)
                    return state;
            }

            return null;
        }

        private bool TryGetReplacementTexture(string sourceTextureName, out Texture2D replacement, out string matchedName)
        {
            replacement = null;
            matchedName = null;

            string textureName = NormalizeTextureName(sourceTextureName);
            if (string.IsNullOrEmpty(textureName))
                return false;

            if (replacementTextures.TryGetValue(textureName, out replacement))
            {
                matchedName = textureName;
                return true;
            }

            return false;
        }

        private static bool IsCompatibleTextureReplacement(Texture source, Texture2D replacement, string textureKey)
        {
            if (IsUnityObjectNull(source) || IsUnityObjectNull(replacement))
                return false;

            // MSC contains unrelated textures that share the generic name "title".
            // Require matching dimensions so the full Wild Vest title cannot replace
            // the small Fishgame title tile (or another unrelated title texture).
            if (string.Equals(textureKey, "title", StringComparison.OrdinalIgnoreCase)
                && (source.width != replacement.width || source.height != replacement.height))
                return false;

            return true;
        }

        private bool TryGetReplacementTextureForSprite(Sprite sprite, out Texture2D replacement, out string matchedName)
        {
            replacement = null;
            matchedName = null;

            if (IsUnityObjectNull(sprite))
                return false;

            if (!IsGameTexture(sprite.texture)) return false;
            if (TryGetReplacementTexture(sprite.name, out replacement, out matchedName))
                return true;

            Texture2D sourceTexture = sprite.texture;
            return !IsUnityObjectNull(sourceTexture)
                && TryGetReplacementTexture(sourceTexture.name, out replacement, out matchedName);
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
            if (sceneTextureKeys.Count == 0)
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

        private static bool IsRallySheetDynamicTexture(string textureName)
        {
            string normalizedTextureName = NormalizeTextureName(textureName);
            for (int i = 0; i < RallySheetDynamicTextureNames.Length; i++)
            {
                if (string.Equals(normalizedTextureName, RallySheetDynamicTextureNames[i], StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            return false;
        }

        private bool HasRallySheetDynamicTextures()
        {
            for (int i = 0; i < RallySheetDynamicTextureNames.Length; i++)
            {
                if (replacementTextures.ContainsKey(RallySheetDynamicTextureNames[i]))
                    return true;
            }

            return false;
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
