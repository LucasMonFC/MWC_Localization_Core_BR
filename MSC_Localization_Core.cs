using MSCLoader;
using UnityEngine;
using System.Collections;
using System.Collections.Generic;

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
        public override string Version => "1.2.7";
        public override string Description => "Núcleo de localização multilíngue para My Summer Car";
        public override Game SupportedGames => Game.MySummerCar;

        // Shared state
        private TranslationDictionary translations;
        private Dictionary<string, Font> customFonts;
        private LocalizationConfig config;
        private TextMeshTranslator translator;
        private string assetsFolder;
        private HashSet<string> loadedFiles;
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
            // PostLoad reads the current setting before it starts the scheduler.
            if (audioSubtitles == null || lateUpdateHandler == null) return;
            if (isReloading)
            {
                audioRefreshPending = true;
                return;
            }
            audioRefreshPending = false;
            audioSubtitles.InitialPass();
            lateUpdateHandler.RefreshSurface(audioSubtitles);
        }

        private void Mod_OnMenuLoad()
        {
            ModConsole.Print($"[{Name}] Menu principal carregado - inicializando núcleo de localização...");
            assetsFolder = ModLoader.GetModAssetsFolder(this);
            // The loader can enter the menu before Update observes the scene change.
            if (surfaces != null)
            {
                ResetScene();
                foreach (var surface in surfaces) surface.ClearTranslations();
            }
            else LocalizationUtils.PruneCaches();
            translatedScenes.Clear();
            currentScene = "MainMenu";
            lastLevel = Application.loadedLevel;

            var pack = ReadPack(null, out var fonts);
            config = pack.Config;
            translations = pack.Translations;
            customFonts = fonts;
            loadedFiles = pack.LoadedFiles;
            translator = new TextMeshTranslator(translations, customFonts, config);

            textureReplacementSurface = new TextureReplacementSurface(
                () => loadTextureMods != null && loadTextureMods.GetValue(),
                () => enableTextureReplacement == null || enableTextureReplacement.GetValue());

            audioSubtitles = new ExpandedAudioSubtitleSurface(
                () => enableExpandedAudioSubtitles == null || enableExpandedAudioSubtitles.GetValue());
            surfaces = new List<ITranslationSurface>
            {
                new FsmGuiTranslator(),
                new ModTextTranslator(textureReplacementSurface),
                new FsmArrayTranslator(),
                new ArrayListProxyHandler(),
                new FsmTextHook(),
                audioSubtitles,
                textureReplacementSurface,
            };

            InitializeSurfaces(pack);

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
            EnterScene("GAME");
            lastLevel = Application.loadedLevel;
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

            // Even a partially loaded first pack has surfaces and can recover through F8.
            if (surfaces == null || isReloading)
                return;

            // Process transitions first so a simultaneous F8 cannot reuse the previous scene's caches.
            int level = Application.loadedLevel;
            if (level == lastLevel && level >= 0)
            {
                if (reloadKey != null && reloadKey.GetKeybindDown()) StartReloadTranslations();
                return;
            }
            string sceneName = Application.loadedLevelName;
            if (string.IsNullOrEmpty(sceneName)) return;
            lastLevel = level;
            EnterScene(sceneName);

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
                RunSurfaceInitialPasses("Inicial ", deferAudio: true);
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

            reloadHandlerObject = new GameObject("MSC_ReloadTranslationsHandler");
            ReloadTranslationsHandler handler = reloadHandlerObject.AddComponent<ReloadTranslationsHandler>();
            handler.Initialize(this);
        }

        private void EnterScene(string sceneName)
        {
            if (currentScene == sceneName) return;
            translatedScenes.Remove(currentScene);
            currentScene = sceneName;
            ResetScene();
            CoreConsole.Print($"[{Name}] Cena alterada para '{sceneName}' - caches limpos");
        }

        private void ResetScene()
        {
            LocalizationUtils.PruneCaches();
            config.ClearTextAdjustmentCaches();
            if (lateUpdateHandler != null) lateUpdateHandler.ClearCache();
            translator.ClearRuntimeCaches();
            foreach (var surface in surfaces) surface.Reset();
            if (lateUpdateHandlerObject != null) Object.Destroy(lateUpdateHandlerObject);
            lateUpdateHandlerObject = null;
            lateUpdateHandler = null;
        }

        private bool ShouldTranslateScene(string scene) { return !translatedScenes.Contains(scene); }
        private void MarkSceneTranslated(string scene) { translatedScenes.Add(scene); }

        private void RunSurfaceInitialPasses(string logPrefix, bool deferAudio = false)
        {
            if (surfaces == null) return;
            bool game = Application.loadedLevelName == "GAME";
            for (int i = 0; i < surfaces.Count; i++)
            {
                // PostLoad starts the scheduler after all audio sources are available.
                if (deferAudio && surfaces[i] == audioSubtitles) continue;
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

        private TranslationPack ReadPack(HashSet<string> previous, out Dictionary<string, Font> fonts)
        {
            bool audioEnabled = enableExpandedAudioSubtitles == null || enableExpandedAudioSubtitles.GetValue();
            var loadedFonts = new Dictionary<string, Font>();
            var pack = TranslationPack.Load(assetsFolder, previous, audioEnabled, candidate =>
            {
                // The first config.txt summary precedes the console filters.
                if (previous == null) CoreConsole.Initialize(showDebugLogs, showWarningLogs);
                LoadCustomFonts(candidate, loadedFonts);
            });
            fonts = loadedFonts;
            return pack;
        }

        private void LoadCustomFonts(LocalizationConfig candidate, Dictionary<string, Font> fonts)
        {
            CoreConsole.Print($"[{Name}] Carregando fontes...");
            if (candidate.FontMappings.Count == 0)
            {
                CoreConsole.Print($"[{Name}] Nenhum mapeamento de fonte configurado - usando fontes padrão");
                return;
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
                    TranslationDiagnostics.Error("fonts.unity3d", 0, "Não foi possível carregar o pacote de fontes.");
                    return;
                }
                foreach (var pair in candidate.FontMappings)
                {
                    Font font = fontBundle.LoadAsset(pair.Value, typeof(Font)) as Font;
                    if (font != null)
                    {
                        fonts[pair.Key] = font;
                        CoreConsole.Print($"[{Name}] Fonte carregada: {pair.Value} para {pair.Key}");
                    }
                    else
                        TranslationDiagnostics.Error("config.txt", candidate.FontLine(pair.Key),
                            $"Fonte '{pair.Value}' ausente em fonts.unity3d.");
                }
                if (fonts.Count > 0)
                    CoreConsole.Print($"[{Name}] Carregou {fonts.Count} fontes customizadas");
            }
            catch (System.Exception ex)
            {
                TranslationDiagnostics.Error("fonts.unity3d", 0, "Erro ao carregar fontes. " + ex.Message);
            }
        }

        private void InitializeSurfaces(TranslationPack pack)
        {
            var context = new TranslationContext(translations, customFonts, config, translator, assetsFolder)
            {
                PreparedTeletext = pack.Teletext,
                PreparedSubtitles = pack.Subtitles
            };
            foreach (var surface in surfaces) surface.Initialize(context);
        }

        // No yields or file reads while the live objects are updated. Already injected
        // HUD and teletext actions retain their references across the reload.
        private void ApplyPack(TranslationPack pack, Dictionary<string, Font> fonts)
        {
            if (lateUpdateHandler != null) lateUpdateHandler.ClearCache();
            foreach (var surface in surfaces)
            {
                surface.Reset();
                surface.ClearTranslations();
            }
            LocalizationUtils.ClearCaches();
            config.ClearTextAdjustmentCaches();
            translator.PrepareForReload();
            config.ReplaceWith(pack.Config);
            translations.ReplaceWith(pack.Translations);
            loadedFiles = pack.LoadedFiles;
            customFonts.Clear();
            foreach (var entry in fonts) customFonts[entry.Key] = entry.Value;
            translator.RebuildFontLookup();
            InitializeSurfaces(pack);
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
            int reloadLevel = Application.loadedLevel;
            string reloadScene = Application.loadedLevelName;
            bool resumeScheduler = false;
            ProgressBarMode progressMode = BeginProgress("MSC Localization Core", 4, "Validando traduções...");
            try
            {
                CoreConsole.Print($"[{Name}] [F8] Recarregando traduções...");
                yield return null;
                if (Application.loadedLevel != reloadLevel || Application.loadedLevelName != reloadScene) yield break;

                if (audioSubtitles.HasSubtitles) loadedFiles.Add(SubtitleData.FileName);
                var pack = ReadPack(loadedFiles, out var fonts);
                if (pack.Errors != 0)
                {
                    string message = $"Recarga cancelada. {pack.Errors} erro(s).";
                    CoreConsole.Print($"[{Name}] [F8] {message}");
                    UpdateProgress(progressMode, 4, message + " " + pack.FirstError);
                    yield break;
                }

                UpdateProgress(progressMode, 1, "Aplicando traduções e fontes...");
                resumeScheduler = lateUpdateHandler != null;
                ApplyPack(pack, fonts);
                translatedScenes.Clear();
                lastLevel = int.MinValue;
                yield return null;
                if (Application.loadedLevel != reloadLevel || Application.loadedLevelName != reloadScene) yield break;

                UpdateProgress(progressMode, 2, "Atualizando os textos da cena...");
                var meshes = LocalizationUtils.GetAllTextMeshesIncludingInactive();
                const int batchSize = 64;
                bool translate = reloadScene == "MainMenu" || reloadScene == "GAME" || reloadScene == "Intro" || reloadScene == "Ending";
                int translated = 0, fontOnly = 0;
                for (int i = 0; i < meshes.Length; i += batchSize)
                {
                    if (i > 0)
                    {
                        UpdateProgress(progressMode, 2, $"Atualizando textos... {i}/{meshes.Length}");
                        yield return null;
                        if (Application.loadedLevel != reloadLevel) yield break;
                    }
                    ApplyMeshes(meshes, i, System.Math.Min(i + batchSize, meshes.Length), translate,
                        true, ref translated, ref fontOnly);
                }
                UpdateProgress(progressMode, 3, "Executando passes iniciais...");
                yield return null;
                if (Application.loadedLevel != reloadLevel || Application.loadedLevelName != reloadScene) yield break;

                currentScene = reloadScene;
                lastLevel = reloadLevel;
                MarkSceneTranslated(reloadScene);
                if (reloadScene == "MainMenu" || reloadScene == "GAME")
                {
                    audioRefreshPending = false;
                    RunSurfaceInitialPasses("Recarregar ");
                }
                else if (reloadScene == "Intro")
                    RunFsmTextHookForScene(reloadScene);
                if (translate) config.ApplyGameObjectAdjustments();
                if (lateUpdateHandler != null)
                {
                    textureReplacementSurface?.ApplyDynamicTextures();
                    resumeScheduler = false;
                    lateUpdateHandler.Initialize(surfaces);
                }
                UpdateProgress(progressMode, 4, $"Recarga concluída. {pack.Warnings} aviso(s).");
                CoreConsole.Print($"[{Name}] [F8] Recarregou {translations.Count} traduções. Reaplicou fontes/ajustes em {translated + fontOnly} TextMeshes.");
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

                // If Unity interrupts reapplication in this scene, resume scheduled work.
                bool refresh = audioRefreshPending;
                audioRefreshPending = false;
                if (Application.loadedLevel == reloadLevel && Application.loadedLevelName == reloadScene)
                {
                    if (resumeScheduler && lateUpdateHandler != null) lateUpdateHandler.Initialize(surfaces);
                    if (refresh) RefreshAudioSubtitles();
                }
            }
        }

        private void TranslateScene()
        {
            var meshes = LocalizationUtils.GetAllTextMeshesIncludingInactive();
            int translated = 0, fontOnly = 0;
            ApplyMeshes(meshes, 0, meshes.Length, true, false, ref translated, ref fontOnly);
            CoreConsole.Print($"[{Name}] Tradução da cena concluída: {translated}/{meshes.Length} objetos TextMesh traduzidos, passe de fonte forçada: {fontOnly}");
        }

        private void ApplyMeshes(TextMesh[] meshes, int begin, int end, bool translate, bool reapplyFonts,
            ref int translated, ref int fontOnly)
        {
            for (int i = begin; i < end; i++)
            {
                TextMesh tm = meshes[i];
                if (tm == null) continue;
                string path = LocalizationUtils.GetGameObjectPath(tm.gameObject);
                if (!translator.ApplySceneText(tm, path, translate, reapplyFonts, out bool onlyFont)) continue;
                if (onlyFont) fontOnly++;
                else translated++;
            }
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
