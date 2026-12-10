using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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

        private readonly Func<bool> getLoadTextureMods;
        private readonly Func<bool> isEnabled;
        private Material[] capturedMaterials;
        private ScreenOverlay[] capturedOverlays;
        private Image[] capturedImages;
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
            if (!ShouldApplyInScene(sceneName) || hasApplied)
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
                CoreConsole.Print($"[{Name}] Aguardando um frame para incluir alvos de textura de mods");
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
                applied += InstallPokerTextureHooks();
            applied += InstallRallySheetTextureHooks(loadedSceneName);

            pendingModTextureApply = false;
            hasApplied = true;
            LogUnmatchedTextures();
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

            return ApplyLoadedTextures();
        }

        public void Reset()
        {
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
            ResetRuntimeState();
        }

        internal void CaptureTextureTargetsBeforeMods()
        {
            if (ShouldLoadTextureMods())
            {
                ClearCapturedTextureTargets();
                return;
            }

            CaptureTextureTargets();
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
            CoreConsole.Print($"[{Name}] Capturou alvos iniciais de textura: {Count(capturedMaterials)} materiais, {Count(capturedOverlays)} overlays, {Count(capturedImages)} imagens");
        }

        private void ClearCapturedTextureTargets()
        {
            capturedMaterials = null;
            capturedOverlays = null;
            capturedImages = null;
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

                int totalPngCount = 0;
                using (ZipFile zip = ZipFile.Read(zipFile))
                {
                    foreach (ZipEntry entry in zip)
                    {
                        if (entry == null || entry.IsDirectory || !IsPngPath(entry.FileName))
                            continue;

                        totalPngCount++;
                        string textureName = Path.GetFileNameWithoutExtension(NormalizeZipPath(entry.FileName));
                        if (string.IsNullOrEmpty(textureName) || !ShouldLoadTextureInScene(textureName, sceneName))
                            continue;

                        sceneTextureKeys.Add(textureName);

                        if (replacementTextures.ContainsKey(textureName))
                            continue;

                        byte[] bytes;
                        using (MemoryStream stream = new MemoryStream())
                        {
                            entry.Extract(stream);
                            bytes = stream.ToArray();
                        }

                        Texture2D texture = LoadPng(bytes, textureName, zipFile + "::" + entry.FileName);
                        if (!IsUnityObjectNull(texture))
                            replacementTextures.Add(textureName, texture);
                    }
                }

                if (totalPngCount > 0)
                    CoreConsole.Print($"[{Name}] Carregou ZIP de texturas '{Path.GetFileName(zipFile)}' com {totalPngCount} substituição(ões) PNG");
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

        private int ApplyMaterialProperty(Material material, string propertyName)
        {
            try
            {
                if (!material.HasProperty(propertyName))
                    return 0;

                Texture currentTexture = material.GetTexture(propertyName);
                if (IsUnityObjectNull(currentTexture))
                    return 0;

                Texture2D replacement;
                string matchedName;
                if (!TryGetReplacementTexture(currentTexture.name, out replacement, out matchedName))
                    return 0;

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

                CoreConsole.Print($"[{Name}] Substituiu {propertyName} '{currentTexture.name}' no material '{material.name}'");
                return 1;
            }
            catch (Exception ex)
            {
                CoreConsole.Warning($"[{Name}] Pulou material '{material.name}' durante substituição de textura: {ex.Message}");
                return 0;
            }
        }

        private int InstallPokerTextureHooks()
        {
            GameObject machine = LocalizationUtils.FindGameObjectIncludingInactive(PokerMachinePath);
            if (machine == null)
            {
                CoreConsole.Warning($"[{Name}] Não encontrou a máquina de pôquer '{PokerMachinePath}'");
                return 0;
            }
            if (machine == hookedPokerMachine)
                return 0;

            int installed = 0;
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
                        if (MSCLoader.PlayMakerExtensions.FsmInject(
                            fsm,
                            state.Name,
                            (Action)delegate
                            {
                                ApplyMaterialProperty(material, "_MainTex");
                            },
                            false,
                            after,
                            false))
                        {
                            installed++;
                        }
                    }
                }
            }

            hookedPokerMachine = machine;
            CoreConsole.Print($"[{Name}] Instalou {installed} hooks de troca de tela na máquina de pôquer");
            return installed;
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
                if (!TryGetReplacementTexture(overlay.texture.name, out replacement, out matchedName) || IsUnityObjectNull(replacement))
                    continue;

                if (ReferenceEquals(overlay.texture, replacement))
                {
                    matchedTextureNames.Add(matchedName);
                    continue;
                }

                if (!originalOverlayTextures.ContainsKey(overlay))
                    originalOverlayTextures.Add(overlay, overlay.texture);

                CopyTextureSettings(overlay.texture, replacement);
                string oldName = overlay.texture.name;
                overlay.texture = replacement;
                matchedTextureNames.Add(matchedName);
                applied++;

                CoreConsole.Print($"[{Name}] Substituiu ScreenOverlay '{oldName}'");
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

                    CoreConsole.Print($"[{Name}] Substituiu sprite de UI Image '{currentSprite.name}' pela textura '{matchedName}'");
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
            if (!IsRallySheetDynamicTexture(currentTexture.name))
                return false;

            Texture2D replacement;
            string matchedName;
            if (!TryGetReplacementTexture(currentTexture.name, out replacement, out matchedName) || IsUnityObjectNull(replacement))
                return false;

            if (ReferenceEquals(currentTexture, replacement))
            {
                matchedTextureNames.Add(matchedName);
                return false;
            }

            CopyTextureSettings(currentTexture, replacement);
            action.texture.Value = replacement;
            matchedTextureNames.Add(matchedName);
            return true;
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

        private bool TryGetReplacementTextureForSprite(Sprite sprite, out Texture2D replacement, out string matchedName)
        {
            replacement = null;
            matchedName = null;

            if (IsUnityObjectNull(sprite))
                return false;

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

        private void LogUnmatchedTextures()
        {
            foreach (string textureName in sceneTextureKeys)
            {
                if (matchedTextureNames.Contains(textureName))
                    continue;
                if (IsRallySheetDynamicTexture(textureName))
                    continue;

                CoreConsole.Print($"[{Name}] PNG não correspondeu a nenhuma textura carregada em {loadedSceneName}: {textureName}.png");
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

        private static int Count<T>(T[] items)
        {
            return items != null ? items.Length : 0;
        }
    }
}
