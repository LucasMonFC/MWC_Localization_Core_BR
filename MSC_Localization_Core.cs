using MSCLoader;
using UnityEngine;
using System.Collections;
using System.Collections.Generic;
using System.IO;

namespace MSC_Localization_Core
{
    public class MSC_Localization_Core : Mod
    {
        private enum ProgressBarMode
        {
            None,
            Existing,
            Created,
        }

        // Mod metadata
        public override string ID => "MSC_Localization_Core_BR";
        public override string Name => "MSC_Localization_Core";
        public override string Author => "LucasMonOficial";
        public override string Version => "1.2.2";
        public override string Description => "Núcleo de localização multilíngue para My Summer Car";
        public override Game SupportedGames => Game.MySummerCar;

        private static readonly string[] MainTranslationFiles = new string[]
        {
            "translate.txt",
            "translate_mod.txt"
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

            Settings.AddHeader("Opções diversas");
            showDebugLogs = Settings.AddCheckBox("showDebugLogs", "Mostrar mensagens de depuração no console", false);
            showWarningLogs = Settings.AddCheckBox("showWarningLogs", "Mostrar avisos / erros no console", false);
        }

        private void Mod_SettingsLoaded()
        {
            UpdateReloadKeyDisplay();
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

            ctx = new TranslationContext(
                translations,
                customFonts,
                config,
                translator,
                ModLoader.GetModAssetsFolder(this));

            textureReplacementSurface = new TextureReplacementSurface(
                () => loadTextureMods != null && loadTextureMods.GetValue(),
                () => enableTextureReplacement == null || enableTextureReplacement.GetValue());

            surfaces = new List<ITranslationSurface>
            {
                new FsmGuiTranslator(),
                new ModTextTranslator(),
                new FsmArrayTranslator(),
                new ArrayListProxyHandler(),
                new FsmTextHook(),
                new SubtitleTimingHandler(),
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
            LocalizationUtils.PruneCaches();
            TranslateScene();
            MarkSceneTranslated("GAME");
            RunSurfaceInitialPasses(null);
            textureReplacementSurface?.ApplyDynamicTextures();
            config.ApplyGameObjectAdjustments();

            // ALL continuous monitoring runs in LateUpdate to get correct timing relative to game updates.
            lateUpdateHandlerObject = new GameObject("MSC_LateUpdateHandler");
            lateUpdateHandler = lateUpdateHandlerObject.AddComponent<LateUpdateHandler>();
            lateUpdateHandler.Initialize(surfaces);
        }

        private void Mod_Update()
        {
            UpdateReloadKeyDisplay();

            if (!hasLoadedTranslations)
                return;

            if (reloadKey != null && reloadKey.GetKeybindDown())
            {
                StartReloadTranslations();
                return;
            }

            // MSC assigns a distinct build index to each scene.
            int level = Application.loadedLevel;
            if (level >= 0 && level == lastLevel) return;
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

            // Initial translation pass for the current scene (covers hot reloads where
            // OnMenuLoad / PostLoad already fired but the scene was reset).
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
                RunSurfaceInitialPasses("Inicial ");
                config.ApplyGameObjectAdjustments();
            }
            else if (sceneName == "Intro" && ShouldTranslateScene("Intro"))
            {
                CoreConsole.Print($"[{Name}] Traduzindo cena da introdução...");
                TranslateScene();
                MarkSceneTranslated("Intro");
                RunFsmTextHookForScene("Intro");
                config.ApplyGameObjectAdjustments();
            }
            else if (sceneName == "Ending" && ShouldTranslateScene("Ending"))
            {
                CoreConsole.Print($"[{Name}] Traduzindo cena final...");
                TranslateScene();
                MarkSceneTranslated("Ending");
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

            reloadHandlerObject = new GameObject("MSC_ReloadTranslationsHandler");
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
                if (!game && (surfaces[i] is ArrayListProxyHandler || surfaces[i] is FsmArrayTranslator
                    || surfaces[i] is FsmGuiTranslator)) continue;
                int count = surfaces[i].InitialPass();
                if (count > 0 && surfaces[i] != textureReplacementSurface)
                    CoreConsole.Print($"[{Name}] {logPrefix ?? string.Empty}{surfaces[i].Name}: traduziu {count}");
            }
        }

        private void RunFsmTextHookForScene(string sceneName)
        {
            if (surfaces == null) return;

            for (int i = 0; i < surfaces.Count; i++)
            {
                FsmTextHook hook = surfaces[i] as FsmTextHook;
                if (hook == null)
                    continue;

                if (hook.ApplyForScene(sceneName))
                    CoreConsole.Print($"[{Name}] FsmTextHook: aplicou traduções FSM fixas em {sceneName}");
            }
        }

        private void LoadAllMainTranslationFiles()
        {
            string assets = ModLoader.GetModAssetsFolder(this);
            foreach (string fileName in MainTranslationFiles)
            {
                string path = Path.Combine(assets, fileName);
                if (!File.Exists(path))
                {
                    CoreConsole.Warning($"[{Name}] Arquivo de tradução não encontrado: {path}");
                    continue;
                }

                Dictionary<string, string> loaded = TranslationFileParser.ParseKeyValueFile(
                    path,
                    normalizeKeys: true,
                    overwriteExisting: true);
                translations.AddAll(loaded);
                translations.LoadPatternsFromFile(path);

                hasLoadedTranslations = true;
                CoreConsole.Print($"[{Name}] Carregou {loaded.Count} traduções de {fileName} ({translations.Count} no total)");
            }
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
            public void Initialize(MSC_Localization_Core owner)
            {
                Object.DontDestroyOnLoad(gameObject);
                StartCoroutine(owner.ReloadTranslationsRoutine());
            }
        }

        private IEnumerator ReloadTranslationsRoutine()
        {
            isReloading = true;
            int reappliedCount = 0;
            ProgressBarMode progressMode = BeginProgress("MSC Localization Core", 7, "Recarregando traduções...");
            try
            {
                CoreConsole.Print($"[{Name}] [F8] Recarregando traduções...");
                yield return null;

                UpdateProgress(progressMode, 1, "Limpando caches...");
                yield return null;

                // Drop translation data
                if (lateUpdateHandler != null) lateUpdateHandler.ClearCache();
                translations.Clear();
                translations.ResetPatterns();
                if (surfaces != null)
                {
                    for (int i = 0; i < surfaces.Count; i++)
                        surfaces[i].ClearTranslations();
                }

                // Clear global caches; let surfaces reset their own runtime state.
                LocalizationUtils.ClearCaches();
                translator.ClearRuntimeCaches();
                config.ClearTextAdjustmentCaches();
                if (surfaces != null)
                {
                    for (int i = 0; i < surfaces.Count; i++)
                        surfaces[i].Reset();
                }

                UpdateProgress(progressMode, 2, "Recarregando configuração e fontes...");
                yield return null;

                // Reload config + fonts + main translation files
                config.LoadConfig(Path.Combine(ModLoader.GetModAssetsFolder(this), "config.txt"));
                customFonts.Clear();
                LoadCustomFonts();

                UpdateProgress(progressMode, 3, "Recarregando arquivos de tradução...");
                yield return null;
                LoadAllMainTranslationFiles();

                UpdateProgress(progressMode, 4, "Reinicializando superfícies...");
                yield return null;

                // Re-init surfaces (each loads its own translation files in Initialize)
                if (surfaces != null)
                {
                    for (int i = 0; i < surfaces.Count; i++)
                        surfaces[i].Initialize(ctx);
                }

                translatedScenes.Clear();
                lastLevel = int.MinValue;

                UpdateProgress(progressMode, 5, "Reaplicando fontes...");
                yield return null;

                // Reapply fonts to existing TextMeshes (re-translate happens via the per-scene initial pass)
                TextMesh[] allTextMeshes = LocalizationUtils.GetAllTextMeshesIncludingInactive();
                const int fontReapplyBatchSize = 64;
                for (int i = 0; i < allTextMeshes.Length; i++)
                {
                    TextMesh tm = allTextMeshes[i];
                    if (tm == null || string.IsNullOrEmpty(tm.text))
                        continue;

                    string path = LocalizationUtils.GetGameObjectPath(tm.gameObject);
                    translator.ApplyCustomFont(tm, path);
                    reappliedCount++;

                    if (i > 0 && i % fontReapplyBatchSize == 0)
                    {
                        UpdateProgress(progressMode, 5, "Reaplicando fontes... " + i + "/" + allTextMeshes.Length);
                        yield return null;
                    }
                }

                UpdateProgress(progressMode, 6, "Executando passes iniciais...");
                yield return null;

                // Force initial passes for the current scene if applicable
                string sceneName = Application.loadedLevelName;
                if (sceneName == "MainMenu" || sceneName == "GAME" || sceneName == "Ending")
                {
                    currentScene = sceneName;
                    MarkSceneTranslated(sceneName);
                    if (sceneName != "Ending")
                        RunSurfaceInitialPasses("Recarregar ");
                    else
                        RunFsmTextHookForScene("Ending");
                    config.ApplyGameObjectAdjustments();
                }

                // Restart LateUpdate driver with the new surface list (instance hasn't changed but its tick state has)
                if (lateUpdateHandler != null)
                {
                    textureReplacementSurface?.ApplyDynamicTextures();
                    lateUpdateHandler.Initialize(surfaces);
                }

                UpdateProgress(progressMode, 7, "Reload concluído.");
                CoreConsole.Print($"[{Name}] [F8] Recarregou {translations.Count} traduções. Reaplicou fontes/ajustes em {reappliedCount} TextMeshes.");
                yield return null;
            }
            finally
            {
                CloseProgress(progressMode);
                isReloading = false;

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
        private const string ObjectName = "MSC_Localization_Core_ProgressCloser";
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
