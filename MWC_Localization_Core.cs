using MSCLoader;
using UnityEngine;
using System.Collections;
using System.Collections.Generic;
using System.IO;

namespace MWC_Localization_Core
{
    public class MWC_Localization_Core : Mod
    {
        private enum ProgressBarMode
        {
            None,
            Existing,
            Created,
        }

        // Mod metadata
        public override string ID => "MWC_Localization_Core_BR";
        public override string Name => "MWC_Localization_Core";
        public override string Author => "potatosalad775&LucasMonOficial";
        public override string Version => "1.6.8";
        public override string Description => "Núcleo de localização multilíngue para My Winter Car";
        public override Game SupportedGames => Game.MyWinterCar;

        private static readonly string[] MainTranslationFiles = new string[]
        {
            "translate_msc.txt",
            "translate.txt",
            "translate_mod.txt"
        };

        // translate_magazine.txt entries are restricted to these object-path prefixes
        // so that short magazine-only tokens (e.g. "h.") cannot leak into unrelated
        // game text. See TranslationDictionary.AddScoped.
        private const string MagazineScopeId = "magazine";
        private static readonly string[] MagazineScopePathPrefixes = new string[]
        {
            "CARPARTS/PARTSYSTEM/PostSystem/",
            "Sheets/YellowPagesMagazine/",
        };

        // Shared state
        private TranslationDictionary translations = new TranslationDictionary();
        private Dictionary<string, Font> customFonts = new Dictionary<string, Font>();
        private LocalizationConfig config;
        private TextMeshTranslator translator;
        private TranslationContext ctx;
        private List<ITranslationSurface> surfaces;

        // Scene state (formerly SceneTranslationManager).
        // Leaving a scene clears its translated flag so we re-translate on return.
        private string currentScene = string.Empty;
        private int lastLevel = int.MinValue;
        private readonly HashSet<string> translatedScenes = new HashSet<string>();

        // LateUpdate driver
        private GameObject lateUpdateHandlerObject;
        private LateUpdateHandler lateUpdateHandler;
        private GameObject reloadHandlerObject;
        private bool isReloading;

        // Font bundle (static so it persists across MSCLoader instance recreation)
        private static AssetBundle fontBundle;
        private bool hasLoadedTranslations = false;

        // MSCLoader settings
        private const string ReloadKeyDisplayPrefix = "Atalho atual de recarga: ";
        private SettingsKeybind reloadKey;
        private SettingsText reloadKeyDisplay;
        private KeyCode lastKey;
        private KeyCode lastModifier;
        private SettingsCheckBox showDebugLogs;
        private SettingsCheckBox showWarningLogs;
        private SettingsCheckBox enableTextureReplacement;
        private SettingsCheckBox loadTextureMods;
        private SettingsCheckBox enableExpandedAudioSubtitles;
        private ExpandedAudioSubtitleSurface audioSubtitles;
        private bool audioRefreshPending;
        private TextureReplacementSurface textureReplacementSurface;

        public override void ModSetup()
        {
            SetupFunction(Setup.ModSettings, Mod_Settings);
            SetupFunction(Setup.ModSettingsLoaded, Mod_SettingsLoaded);
            SetupFunction(Setup.OnMenuLoad, Mod_OnMenuLoad);
            SetupFunction(Setup.PreLoad, Mod_PreLoad, "Capturando texturas originais...");
            SetupFunction(Setup.PostLoad, Mod_PostLoad, "Aplicando localização...");
            SetupFunction(Setup.Update, Mod_Update);
        }

        private void Mod_Settings()
        {
            Keybind.AddHeader("Atalhos do plugin de localização");
            reloadKey = Keybind.Add("reloadKey", "Recarregar traduções", KeyCode.F8);

            Settings.AddHeader("Configurações");
            lastKey = reloadKey?.GetKeyValue ?? KeyCode.F8;
            lastModifier = reloadKey?.GetModifierValue ?? KeyCode.None;
            reloadKeyDisplay = Settings.AddText(ReloadKeyDisplayPrefix + GetReloadKeybindLabel());

            Settings.AddHeader("Texturas");
            enableTextureReplacement = Settings.AddCheckBox("enableTextureReplacement", "Ativar substituição de texturas", true);
            loadTextureMods = Settings.AddCheckBox("loadTextureMods", "Carregar texturas de mods", false);

            Settings.AddHeader("Legendas");
            enableExpandedAudioSubtitles = Settings.AddCheckBox(
                "enableExpandedAudioSubtitles",
                "Ativar legendas expandidas",
                true, RefreshAudioSubtitles);

            Settings.AddHeader("Opções diversas");
            showDebugLogs = Settings.AddCheckBox("showDebugLogs", "Mostrar mensagens de depuração no console", false);
            showWarningLogs = Settings.AddCheckBox("showWarningLogs", "Mostrar avisos / erros no console", false);
        }

        private void Mod_SettingsLoaded()
        {
            UpdateReloadKeyDisplay();
            RefreshAudioSubtitles();
        }

        private void RefreshAudioSubtitles()
        {
            if (audioSubtitles == null) return;
            if (isReloading)
            {
                audioRefreshPending = true;
                return;
            }
            audioRefreshPending = false;
            audioSubtitles.InitialPass();
            if (lateUpdateHandler != null)
                lateUpdateHandler.RefreshSurface(audioSubtitles);
        }

        private void Mod_OnMenuLoad()
        {
            ModConsole.Print($"[{Name}] Menu principal carregado - inicializando núcleo de localização...");

            translations = new TranslationDictionary();
            customFonts = new Dictionary<string, Font>();

            config = new LocalizationConfig();
            config.LoadConfig(Path.Combine(ModLoader.GetModAssetsFolder(this), "config.txt"));

            CoreConsole.Initialize(showDebugLogs, showWarningLogs);

            translatedScenes.Clear();
            currentScene = string.Empty;
            lastLevel = int.MinValue;

            LoadCustomFonts();

            translator = new TextMeshTranslator(translations, customFonts, config);

            LoadAllMainTranslationFiles();
            LoadMagazineFormatTranslations();

            ctx = new TranslationContext(
                translations,
                customFonts,
                config,
                translator,
                ModLoader.GetModAssetsFolder(this));

            textureReplacementSurface = new TextureReplacementSurface(
                () => loadTextureMods != null && loadTextureMods.GetValue(),
                () => enableTextureReplacement == null || enableTextureReplacement.GetValue());

            audioSubtitles = new ExpandedAudioSubtitleSurface(
                () => enableExpandedAudioSubtitles == null || enableExpandedAudioSubtitles.GetValue());
            surfaces = new List<ITranslationSurface>
            {
                new FsmGuiTranslator(),
                new FsmArrayTranslator(),
                new ArrayListProxyHandler(),
                new HashTableProxyHandler(),
                new FsmTextHook(),
                new ModTextTranslator(),
                audioSubtitles,
                textureReplacementSurface,
            };

            for (int i = 0; i < surfaces.Count; i++)
                surfaces[i].Initialize(ctx);

            CoreConsole.Print($"[{Name}] Atalho de recarga atual: {GetReloadKeybindLabel()}");
            CoreConsole.Print($"[{Name}] Traduzindo Menu Principal...");
            TranslateScene();
            MarkSceneTranslated("MainMenu");
            RunSurfaceInitialPasses(null);
            config.ApplyGameObjectAdjustments();
        }

        private void Mod_PreLoad()
        {
            if (textureReplacementSurface != null)
                textureReplacementSurface.CaptureTextureTargetsBeforeMods();
        }

        private void Mod_PostLoad()
        {
            ModConsole.Print($"[{Name}] Jogo totalmente carregado - traduzindo...");
            TranslateScene();
            MarkSceneTranslated("GAME");
            RunSurfaceInitialPasses(null);
            textureReplacementSurface?.ApplyDynamicTextures();
            config.ApplyGameObjectAdjustments();

            // ALL continuous monitoring runs in LateUpdate to get correct timing relative to game updates.
            lateUpdateHandlerObject = new GameObject("MWC_LateUpdateHandler");
            lateUpdateHandler = lateUpdateHandlerObject.AddComponent<LateUpdateHandler>();
            lateUpdateHandler.Initialize(surfaces);
        }

        private void Mod_Update()
        {
            UpdateReloadKeyDisplay();

            if (!hasLoadedTranslations || isReloading)
                return;

            if (reloadKey != null && reloadKey.GetKeybindDown())
            {
                StartReloadTranslations();
                return;
            }

            // MWC uses distinct build indices. Only fetch the scene string on transitions.
            int level = Application.loadedLevel;
            if (level == lastLevel && level >= 0) return;
            string sceneName = Application.loadedLevelName;
            if (string.IsNullOrEmpty(sceneName)) return;
            lastLevel = level;
            bool sceneChanged = UpdateScene(sceneName);

            if (sceneChanged)
            {
                LocalizationUtils.PruneCaches();

                if (lateUpdateHandler != null)
                    lateUpdateHandler.ClearCache();
                if (translator != null)
                    translator.ClearRuntimeCaches();

                if (surfaces != null)
                {
                    for (int i = 0; i < surfaces.Count; i++)
                        surfaces[i].Reset();
                }

                if (lateUpdateHandlerObject != null)
                {
                    Object.Destroy(lateUpdateHandlerObject);
                    lateUpdateHandlerObject = null;
                    lateUpdateHandler = null;
                }

                CoreConsole.Print($"[{Name}] Cena alterada para '{sceneName}' - caches limpos");
            }

            // Run the early pass once per scene. F8 owns its own pass while reloading.
            if (sceneName == "MainMenu" && ShouldTranslateScene("MainMenu"))
            {
                CoreConsole.Print($"[{Name}] Traduzindo Menu Principal...");
                TranslateScene();
                MarkSceneTranslated("MainMenu");
                RunSurfaceInitialPasses(null);
                config.ApplyGameObjectAdjustments();
            }
            else if (sceneName == "GAME" && ShouldTranslateScene("GAME"))
            {
                CoreConsole.Print($"[{Name}] Traduzindo cena do jogo...");
                TranslateScene();
                MarkSceneTranslated("GAME");
                // The classifieds cover is composed during loading from the scene materials.
                RunSurfaceInitialPasses("Initial ");
                config.ApplyGameObjectAdjustments();
            }
            else if (sceneName == "Intro" && ShouldTranslateScene("Intro"))
            {
                CoreConsole.Print($"[{Name}] Traduzindo cena da introdução...");
                TranslateScene();
                MarkSceneTranslated("Intro");
                config.ApplyGameObjectAdjustments();
            }
        }

        private string GetReloadKeybindLabel()
        {
            return reloadKey != null ? reloadKey.GetKeybindValue : "F8";
        }

        private void UpdateReloadKeyDisplay()
        {
            if (reloadKeyDisplay == null || reloadKey == null)
                return;

            // GetKeybindValue formats an enum as text. Only do that on a real change.
            if (lastKey == reloadKey.GetKeyValue && lastModifier == reloadKey.GetModifierValue)
                return;

            lastKey = reloadKey.GetKeyValue;
            lastModifier = reloadKey.GetModifierValue;
            reloadKeyDisplay.SetValue(ReloadKeyDisplayPrefix + GetReloadKeybindLabel());
        }

        private ProgressBarMode BeginProgress(string title, int maxValue, string status)
        {
            try
            {
                if (ModUI.isProgressBarActive)
                {
                    ModUI.UpdateProgressBarSetup(title, maxValue);
                    ModUI.UpdateProgressBar(0, status);
                    return ProgressBarMode.Existing;
                }

                ModUI.CreateProgressBar(title, maxValue, status);
                return ProgressBarMode.Created;
            }
            catch
            {
                return ProgressBarMode.None;
            }
        }

        private void UpdateProgress(ProgressBarMode progressMode, int progress, string status)
        {
            if (progressMode == ProgressBarMode.None)
                return;

            try
            {
                ModUI.UpdateProgressBar(progress, status);
            }
            catch
            {
            }
        }

        private void CloseProgress(ProgressBarMode progressMode)
        {
            if (progressMode != ProgressBarMode.Created)
                return;

            try
            {
                ProgressBarCloseHandler.Schedule(1.5f);
            }
            catch
            {
            }
        }

        private void StartReloadTranslations()
        {
            if (isReloading)
                return;

            if (reloadHandlerObject != null)
                Object.Destroy(reloadHandlerObject);

            reloadHandlerObject = new GameObject("MWC_ReloadTranslationsHandler");
            ReloadTranslationsHandler handler = reloadHandlerObject.AddComponent<ReloadTranslationsHandler>();
            handler.Initialize(this);
        }

        // Scene tracking (formerly SceneTranslationManager). Leaving a known scene
        // clears its translated flag so returning to it re-runs the initial pass.
        private bool UpdateScene(string newScene)
        {
            if (string.IsNullOrEmpty(newScene) || currentScene == newScene)
                return false;

            if (!string.IsNullOrEmpty(currentScene))
                translatedScenes.Remove(currentScene);

            currentScene = newScene;
            return true;
        }

        private bool ShouldTranslateScene(string scene) { return !translatedScenes.Contains(scene); }
        private void MarkSceneTranslated(string scene) { translatedScenes.Add(scene); }

        private void RunSurfaceInitialPasses(string logPrefix)
        {
            if (surfaces == null) return;
            bool game = Application.loadedLevelName == "GAME";
            for (int i = 0; i < surfaces.Count; i++)
            {
                // These proxy trees exist only in GAME. Avoid inactive-object scans in the menu.
                if (!game && (surfaces[i] is ArrayListProxyHandler || surfaces[i] is HashTableProxyHandler
                    || surfaces[i] is FsmArrayTranslator)) continue;
                int count = surfaces[i].InitialPass();
                if (count > 0 && surfaces[i] != textureReplacementSurface)
                    CoreConsole.Print($"[{Name}] {logPrefix ?? string.Empty}{surfaces[i].Name}: traduziu {count}");
            }
        }

        private void LoadAllMainTranslationFiles()
        {
            string assets = ModLoader.GetModAssetsFolder(this);
            foreach (string fileName in MainTranslationFiles)
            {
                string path = Path.Combine(assets, fileName);
                var lines = TranslationFileParser.ReadLines(path);
                if (lines == null)
                {
                    CoreConsole.Warning($"[{Name}] Arquivo de tradução não encontrado: {path}");
                    continue;
                }

                Dictionary<string, string> loaded = TranslationFileParser.ParseKeyValueLines(
                    lines,
                    normalizeKeys: true,
                    overwriteExisting: true);
                translations.AddAll(loaded);
                translations.LoadPatterns(path, lines);

                hasLoadedTranslations = true;
                CoreConsole.Print($"[{Name}] Carregou {loaded.Count} traduções de {fileName} ({translations.Count} no total)");
            }
        }

        private void LoadMagazineFormatTranslations()
        {
            string path = Path.Combine(ModLoader.GetModAssetsFolder(this), "translate_magazine.txt");
            Dictionary<string, string> loaded = TranslationFileParser.ParseKeyValueFile(
                path,
                normalizeKeys: true,
                overwriteExisting: true);

            string phoneLabel;
            if (!loaded.TryGetValue("PHONE", out phoneLabel) || string.IsNullOrEmpty(phoneLabel))
                phoneLabel = "PHONE";

            translations.AddScoped(MagazineScopeId, MagazineScopePathPrefixes, loaded);
            translations.AddScopedEntry(MagazineScopeId, "h.", string.Empty);
            translations.AddScopedEntry(MagazineScopeId, ",- puh.", " MK, " + phoneLabel + " -");
            hasLoadedTranslations = true;

            if (File.Exists(path))
                CoreConsole.Print($"[{Name}] Carregou {loaded.Count} traduções de revista de translate_magazine.txt (com escopo)");
            else
                CoreConsole.Warning($"[{Name}] Arquivo de formato de revista não encontrado: {path}; usando rótulo padrão de telefone");
        }

        bool LoadCustomFonts()
        {
            CoreConsole.Print($"[{Name}] Carregando fontes...");

            if (config.FontMappings.Count == 0)
            {
                CoreConsole.Print($"[{Name}] Nenhum mapeamento de fonte configurado - usando fontes padrão");
                return false;
            }

            try
            {
                if (fontBundle == null)
                {
                    fontBundle = LoadAssets.LoadBundle(this, "fonts.unity3d");
                    CoreConsole.Print($"[{Name}] Bundle carregado, resultado: {(fontBundle == null ? "NULL" : "NOT NULL")}");
                }

                if (fontBundle == null)
                {
                    CoreConsole.Warning($"[{Name}] Falha ao carregar bundle de fontes");
                    return false;
                }

                foreach (var pair in config.FontMappings)
                {
                    if (string.IsNullOrEmpty(pair.Key) || string.IsNullOrEmpty(pair.Value))
                        continue;

                    Font font = fontBundle.LoadAsset(pair.Value, typeof(Font)) as Font;
                    if (font != null)
                    {
                        customFonts[pair.Key] = font;
                        CoreConsole.Print($"[{Name}] Fonte carregada: {pair.Value} para {pair.Key}");
                    }
                    else
                    {
                        CoreConsole.Warning($"[{Name}] Falha ao carregar asset de fonte: {pair.Value}");
                    }
                }

                if (customFonts.Count > 0)
                {
                    CoreConsole.Print($"[{Name}] Carregou {customFonts.Count} fontes customizadas");
                    return true;
                }

                CoreConsole.Warning($"[{Name}] Nenhuma fonte carregada do bundle");
                return false;
            }
            catch (System.Exception ex)
            {
                CoreConsole.Error($"[{Name}] Falha ao carregar fontes: {ex.Message}");
                return false;
            }
        }

        private sealed class ReloadTranslationsHandler : MonoBehaviour
        {
            public void Initialize(MWC_Localization_Core owner)
            {
                Object.DontDestroyOnLoad(gameObject);
                StartCoroutine(owner.ReloadTranslationsRoutine());
            }
        }

        private IEnumerator ReloadTranslationsRoutine()
        {
            isReloading = true;
            int reloadLevel = Application.loadedLevel;
            string reloadScene = Application.loadedLevelName;
            int reappliedCount = 0;
            ProgressBarMode progressMode = BeginProgress("MWC Localization Core", 7, "Recarregando traduções...");
            try
            {
                CoreConsole.Print($"[{Name}] [F8] Recarregando traduções...");
                yield return null;

                UpdateProgress(progressMode, 1, "Limpando caches...");
                yield return null;

                if (Application.loadedLevel != reloadLevel) yield break;

                // Drop translation data
                if (lateUpdateHandler != null) lateUpdateHandler.ClearCache();
                translations.Clear();
                translations.ResetPatterns();
                if (surfaces != null)
                {
                    for (int i = 0; i < surfaces.Count; i++)
                        surfaces[i].ClearTranslations();
                }

                // Clear global + service caches; let surfaces reset their own runtime state.
                LocalizationUtils.ClearCaches();
                translator.ClearRuntimeCaches();
                config.ClearTextAdjustmentCaches();
                if (surfaces != null)
                {
                    for (int i = 0; i < surfaces.Count; i++)
                        surfaces[i].Reset();
                }

                // Keep the data replacement atomic. A scene change must never see
                // cleared dictionaries or partially initialized surfaces.
                UpdateProgress(progressMode, 2, "Recarregando configuração e fontes...");

                // Reload config + fonts + main translation files
                config.LoadConfig(Path.Combine(ModLoader.GetModAssetsFolder(this), "config.txt"));
                customFonts.Clear();
                LoadCustomFonts();
                translator.RebuildFontNameLookup();

                UpdateProgress(progressMode, 3, "Recarregando arquivos de tradução...");
                LoadAllMainTranslationFiles();
                LoadMagazineFormatTranslations();

                UpdateProgress(progressMode, 4, "Reinicializando superfícies...");

                // Re-init surfaces (each loads its own translation files in Initialize)
                if (surfaces != null)
                {
                    for (int i = 0; i < surfaces.Count; i++)
                        surfaces[i].Initialize(ctx);
                }

                translatedScenes.Clear();
                lastLevel = int.MinValue;

                UpdateProgress(progressMode, 5, "Reaplicando traduções e fontes...");
                yield return null;
                if (Application.loadedLevel != reloadLevel) yield break;

                TextMesh[] allTextMeshes = LocalizationUtils.GetAllTextMeshesIncludingInactive();
                const int batchSize = 64;
                bool translate = reloadScene == "MainMenu" || reloadScene == "GAME" || reloadScene == "Intro";
                for (int i = 0; i < allTextMeshes.Length; i++)
                {
                    if (i > 0 && i % batchSize == 0)
                    {
                        UpdateProgress(progressMode, 5, "Reaplicando traduções e fontes... " + i + "/" + allTextMeshes.Length);
                        yield return null;
                        if (Application.loadedLevel != reloadLevel) yield break;
                    }

                    TextMesh tm = allTextMeshes[i];
                    if (tm == null) continue;
                    string path = LocalizationUtils.GetGameObjectPath(tm.gameObject);
                    // Translated meshes already receive their mapped font. Reapply
                    // fonts to the remaining labels too, including forced-font paths.
                    if (!translate || !translator.TranslateAndApplyFont(tm, path))
                    {
                        if (string.IsNullOrEmpty(tm.text) && !LocalizationConfig.IsForcedFontPath(path))
                            continue;
                        translator.ApplyCustomFont(tm, path);
                    }
                    reappliedCount++;
                }

                UpdateProgress(progressMode, 6, "Executando passes iniciais...");
                yield return null;
                if (Application.loadedLevel != reloadLevel || Application.loadedLevelName != reloadScene)
                    yield break;

                currentScene = reloadScene;
                lastLevel = reloadLevel;
                MarkSceneTranslated(reloadScene);
                if (reloadScene == "MainMenu" || reloadScene == "GAME")
                {
                    audioRefreshPending = false;
                    RunSurfaceInitialPasses("Recarregar ");
                }
                if (translate) config.ApplyGameObjectAdjustments();

                // Restart LateUpdate driver with the new surface list (instance hasn't changed but its tick state has)
                if (lateUpdateHandler != null)
                {
                    textureReplacementSurface?.ApplyDynamicTextures();
                    lateUpdateHandler.Initialize(surfaces);
                }

                UpdateProgress(progressMode, 7, "Reload concluido.");
                CoreConsole.Print($"[{Name}] [F8] Recarregou {translations.Count} traduções. Reaplicou fontes/ajustes em {reappliedCount} TextMeshes.");
                yield return null;
            }
            finally
            {
                CloseProgress(progressMode);
                isReloading = false;
                if (audioRefreshPending && Application.loadedLevel == reloadLevel)
                    RefreshAudioSubtitles();
                audioRefreshPending = false;

                if (reloadHandlerObject != null)
                {
                    Object.Destroy(reloadHandlerObject);
                    reloadHandlerObject = null;
                }
            }
        }

        void TranslateScene()
        {
            // Find all TextMesh components in the scene, including inactive objects.
            TextMesh[] allTextMeshes = LocalizationUtils.GetAllTextMeshesIncludingInactive();
            int translatedCount = 0;
            int forcedFontAppliedCount = 0;

            foreach (TextMesh tm in allTextMeshes)
            {
                if (tm == null)
                    continue;

                string path = LocalizationUtils.GetGameObjectPath(tm.gameObject);

                // Successful translation already applied the mapped font and adjustments.
                if (translator.TranslateAndApplyFont(tm, path))
                    translatedCount++;
                else if (LocalizationConfig.IsForcedFontPath(path) && translator.ApplyFontOnly(tm, path))
                    forcedFontAppliedCount++;
            }

            CoreConsole.Print($"[{Name}] Tradução da cena concluída: {translatedCount}/{allTextMeshes.Length} objetos TextMesh traduzidos, passe de fonte forçada: {forcedFontAppliedCount}");
        }
    }

    internal sealed class ProgressBarCloseHandler : MonoBehaviour
    {
        private const string ObjectName = "MWC_Localization_Core_ProgressCloser";
        private float closeTime;

        public static void Schedule(float delaySeconds)
        {
            GameObject existing = GameObject.Find(ObjectName);
            if (existing != null)
                UnityEngine.Object.Destroy(existing);

            GameObject go = new GameObject(ObjectName);
            UnityEngine.Object.DontDestroyOnLoad(go);

            ProgressBarCloseHandler handler = go.AddComponent<ProgressBarCloseHandler>();
            handler.closeTime = Time.realtimeSinceStartup + delaySeconds;
        }

        private void Update()
        {
            if (Time.realtimeSinceStartup < closeTime)
                return;

            try
            {
                ModUI.CloseProgressBar();
            }
            catch
            {
            }

            UnityEngine.Object.Destroy(gameObject);
        }
    }
}
