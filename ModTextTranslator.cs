using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using Harmony;
using UnityEngine;
using UnityEngine.UI;

namespace MSC_Localization_Core
{
    /// <summary>
    /// Translates text owned by optional mods that write directly to TextMesh or
    /// Unity UI Text instead of using the vanilla PlayMaker GUI FSMs.
    /// </summary>
    public sealed class ModTextTranslator : ITranslationSurface
    {
        private const int MaxAttachAttempts = 15;
        private const string PowerDrillAssemblyName = "PowerDrill";
        private const string PowerDrillCatalogueTypeName = "PowerDrill.Catalogue";
        private const string PowerDrillCatalogueHostName = "Nokka Impact Wrench";
        private const string PowerDrillProductPath = "Sheets/Magazine/Products/nokka impact(Clone)";
        private const string PowerDrillOrderLine = "akku iskuavain";
        private const string DirtTrackAssemblyName = "DirtTrackRacing";
        private const string DirtTrackRootPath = "DIRTTRACK_UI";
        private const string MscModApiAssemblyName = "MscModApi";
        private const string MscModApiShopTypeName = "MscModApi.Shopping.Shop";
        private const string SatsumaTurboChargerAssemblyName = "SatsumaTurboCharger";
        private const string ModsShopAssemblyName = "ModsShop";
        private const string ModsShopCartComponentName = "ModsShop.ShoppingCartUI";
        private const string DeliveryJobsAssemblyName = "DeliveryJobs";
        private const string GoKartAssemblyName = "GoKart";
        private const string DeliveryJobsJobMapComponentName = "DeliveryJobs.JobMap";
        private const string DeliveryJobsPackageComponentName = "DeliveryJobs.DeliveryPackage";
        private const string DeliveryJobsDestinationSignComponentName = "DeliveryJobs.DestinationSign";
        private const string DeliveryJobsCanvasPath = "DeliveryJobs Canvas";
        private const string DeliveryJobsAccentFontName = "Alphabetized";
        private const string DeliveryJobsDestinationSignKeyPrefix = "DeliveryJobs|DestinationSign|";

        private sealed class TextMeshGroup
        {
            public readonly string AssemblyName;
            public readonly string SceneName;
            public readonly string[] Paths;

            public TextMeshGroup(string assemblyName, string sceneName, params string[] paths)
            {
                AssemblyName = assemblyName;
                SceneName = sceneName;
                Paths = paths;
            }
        }

        private static readonly TextMeshGroup[] TextMeshGroups = new TextMeshGroup[]
        {
            new TextMeshGroup(
                "LetItRust",
                "GAME",
                "GUI/HUD/FleetariDialoguePrompt",
                "GUI/HUD/FleetariDialoguePrompt/HUDLabelShadow",
                "GUI/HUD/VenttiDialoguePrompt",
                "GUI/HUD/VenttiDialoguePrompt/HUDLabelShadow"),

            new TextMeshGroup(
                "FishingMod",
                "GAME",
                "selltext",
                "comptext"),

            new TextMeshGroup(
                "BetterMSC",
                "GAME",
                "GUI/Indicators/AnswerHint",
                "GUI/Indicators/AnswerHint/Shadow",
                "GUI/Indicators/AnswerHint/HUDLabelShadow"),

            new TextMeshGroup(
                "CDPlayer",
                "MainMenu",
                "Interface/Songs/LoadingCD"),
        };

        private readonly Dictionary<string, DirectTextMeshTranslator> attachedTextMeshComponents = new Dictionary<string, DirectTextMeshTranslator>();
        private TranslationDictionary translations;
        private Dictionary<string, Font> customFonts;
        private TextMeshTranslator textMeshTranslator;
        private readonly Dictionary<string, Assembly> loadedAssemblies = new Dictionary<string, Assembly>(StringComparer.OrdinalIgnoreCase);
        private int assemblyCount;
        private int activeTextMeshTargetCount;
        private bool dirtTrackAssemblyLoaded;
        private bool mscModApiShopAssemblyLoaded;
        private bool modsShopAssemblyLoaded;
        private bool deliveryJobsAssemblyLoaded;
        private bool goKartHooksChecked;
        private bool powerDrillAssemblyLoaded;
        private Component powerDrillCatalogue;
        private bool powerDrillTranslationApplied;
        private int powerDrillAttachAttempts;
        private int textMeshAttachAttempts;
        private int dirtTrackAttachAttempts;
        private int mscModApiShopAttachAttempts;
        private int modsShopAttachAttempts;
        private int deliveryJobsAttachAttempts;
        private int deliveryJobsSignAttachAttempts;
        private int deliveryJobsPackagePrefabHookAttempts;
        private bool dirtTrackAttached;
        private bool mscModApiShopAttached;
        private bool modsShopAttached;
        private bool deliveryJobsAttached;
        private bool deliveryJobsUiAttached;
        private bool deliveryJobsSignTextAttached;
        private bool deliveryJobsPackagePrefabHooked;
        private bool hasSupportedModAssemblyLoaded;
        private readonly Dictionary<int, float> deliveryJobsPackageInfoBaseCharacterSizes = new Dictionary<int, float>();

        private readonly TextureReplacementSurface textureSurface;
        private static ModTextTranslator goKartTranslator;
        private static MethodInfo goKartSetText;
        private static FieldInfo goKartSignRoot;
        private static bool goKartPrintHooked;

        // Keep only the last layout per sign. F8 replays the original lines.
        private sealed class GoKartSignText
        {
            public string Source;
            public string Translated;
            public int Revision;
        }

        private static readonly Dictionary<object, GoKartSignText> goKartSigns = new Dictionary<object, GoKartSignText>();

        public ModTextTranslator() { }

        internal ModTextTranslator(TextureReplacementSurface textureSurface)
        {
            this.textureSurface = textureSurface;
        }

        public string Name { get { return "ModTextTranslator"; } }
        public SurfaceCadence Cadence { get { return SurfaceCadence.Slow; } }
        public bool IsComplete
        {
            get
            {
                if (!hasSupportedModAssemblyLoaded)
                    return true;

                return IsCurrentlyComplete();
            }
        }

        public void Initialize(TranslationContext ctx)
        {
            translations = ctx.Translations;
            customFonts = ctx.CustomFonts;
            textMeshTranslator = ctx.Translator;
            if (goKartTranslator != this || Application.loadedLevelName != "GAME")
                goKartSigns.Clear();
            RefreshLoadedAssemblies();
            InstallGoKartHooks();
            if (Application.loadedLevelName == "GAME")
                RefreshGoKartSigns();
        }

        private void InstallGoKartHooks()
        {
            goKartTranslator = this;
            if (goKartHooksChecked)
                return;

            Type sign = FindLoadedType(GoKartAssemblyName, "GoKartDevelopment.KartRaceSign");
            if (sign == null)
                return;
            goKartHooksChecked = true;

            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
            try
            {
                if (goKartSetText != null && goKartPrintHooked)
                    return;

                var harmony = HarmonyInstance.Create("MSC_Localization_Core_BR.GoKart");
                if (goKartSetText == null)
                {
                    var draw = sign.GetMethod("SetText", flags, null, new[] { typeof(string) }, null);
                    goKartSignRoot = sign.GetField("Root", flags);
                    if (draw != null && goKartSignRoot != null)
                    {
                        harmony.Patch(draw, new HarmonyMethod(typeof(ModTextTranslator).GetMethod(
                            nameof(TranslateGoKartSign), BindingFlags.Static | BindingFlags.NonPublic)), null, null);
                        goKartSetText = draw;
                    }
                }
                if (!goKartPrintHooked)
                {
                    var shop = sign.Assembly.GetType("GoKartDevelopment.KartShopLayout");
                    var print = shop?.GetMethod("PrintedMaterial", flags, null, new[] { typeof(string), typeof(string) }, null);
                    if (print != null && print.ReturnType == typeof(Material))
                    {
                        harmony.Patch(print, null, new HarmonyMethod(typeof(ModTextTranslator).GetMethod(
                            nameof(ApplyGoKartArtwork), BindingFlags.Static | BindingFlags.NonPublic)), null);
                        goKartPrintHooked = true;
                    }
                }
            }
            catch (Exception ex)
            {
                CoreConsole.Warning("[ModTextTranslator] Falha ao configurar as placas do GoKart: " + ex.Message);
            }
        }

        private static void RefreshGoKartSigns()
        {
            if (goKartSetText == null)
                return;

            // F8 must redraw signs that the shop normally writes just once.
            foreach (var sign in new List<object>(goKartSigns.Keys))
            {
                if ((goKartSignRoot.GetValue(sign) as GameObject) == null)
                {
                    goKartSigns.Remove(sign);
                    continue;
                }

                try
                {
                    goKartSetText.Invoke(sign, new object[] { goKartSigns[sign].Source });
                }
                catch (Exception ex)
                {
                    CoreConsole.Warning("[ModTextTranslator] Falha ao redesenhar placa do GoKart: " + ex.GetBaseException().Message);
                }
            }
        }

        // GoKart rasterizes these lines into a texture, bypassing the HUD and TextMesh.
        private static void TranslateGoKartSign(object __instance, ref string value)
        {
            if (string.IsNullOrEmpty(value))
                return;
            var dictionary = goKartTranslator.translations;
            if (!goKartSigns.TryGetValue(__instance, out var layout))
                goKartSigns.Add(__instance, layout = new GoKartSignText());
            if (layout.Source != value || layout.Revision != dictionary.Revision)
            {
                bool changed = false;
                string[] rows = value.Split('\n');
                for (int i = 0; i < rows.Length; i++)
                {
                    if (!dictionary.TryTranslate(rows[i], null, out string translated) || translated == rows[i])
                        continue;
                    rows[i] = translated;
                    changed = true;
                }
                layout.Source = value;
                layout.Translated = changed ? string.Join("\n", rows) : value;
                layout.Revision = dictionary.Revision;
            }
            value = layout.Translated;
        }

        // The shop can create these materials after the regular texture pass.
        private static void ApplyGoKartArtwork(Material __result)
        {
            goKartTranslator.textureSurface?.ApplyModMainTexture(__result);
        }

        public int InitialPass()
        {
            return TryAttach(true);
        }

        public int MonitorTick(float deltaTime)
        {
            return TryAttach(false);
        }

        public void Reset()
        {
            if (Application.loadedLevelName != "GAME")
                goKartSigns.Clear();

            attachedTextMeshComponents.Clear();
            activeTextMeshTargetCount = 0;
            dirtTrackAssemblyLoaded = false;
            mscModApiShopAssemblyLoaded = false;
            modsShopAssemblyLoaded = false;
            deliveryJobsAssemblyLoaded = false;
            powerDrillAssemblyLoaded = false;
            powerDrillCatalogue = null;
            powerDrillTranslationApplied = false;
            powerDrillAttachAttempts = 0;
            textMeshAttachAttempts = 0;
            dirtTrackAttachAttempts = 0;
            mscModApiShopAttachAttempts = 0;
            modsShopAttachAttempts = 0;
            deliveryJobsAttachAttempts = 0;
            deliveryJobsSignAttachAttempts = 0;
            deliveryJobsPackagePrefabHookAttempts = 0;
            dirtTrackAttached = false;
            mscModApiShopAttached = false;
            modsShopAttached = false;
            deliveryJobsAttached = false;
            deliveryJobsUiAttached = false;
            deliveryJobsSignTextAttached = false;
            deliveryJobsPackagePrefabHooked = false;
            hasSupportedModAssemblyLoaded = false;
            deliveryJobsPackageInfoBaseCharacterSizes.Clear();
        }

        public void ClearTranslations() { }

        private int TryAttach(bool initialPass)
        {
            string sceneName = Application.loadedLevelName;
            bool isGameScene = sceneName == "GAME";
            bool isMainMenu = sceneName == "MainMenu";
            if (!isGameScene && !isMainMenu)
                return 0;

            RefreshLoadedAssemblies();
            if (isGameScene && initialPass)
                InstallGoKartHooks();
            RefreshActiveModState(sceneName);

            if (!hasSupportedModAssemblyLoaded)
                return 0;

            int attached = 0;
            attached += TryAttachTextMeshes(sceneName);
            attached += TryAttachPowerDrillTextMesh();
            if (isGameScene)
            {
                attached += TryAttachDirtTrackUi();
                attached += TryAttachMscModApiShopUi();
                attached += TryAttachModsShopUi();
                attached += TryAttachDeliveryJobsUi(initialPass);
            }
            return attached;
        }

        private int TryAttachTextMeshes(string sceneName)
        {
            if (textMeshTranslator == null || activeTextMeshTargetCount == 0 || textMeshAttachAttempts >= MaxAttachAttempts)
                return 0;

            textMeshAttachAttempts++;
            int attached = 0;
            for (int i = 0; i < TextMeshGroups.Length; i++)
            {
                TextMeshGroup group = TextMeshGroups[i];
                if (group.SceneName != sceneName)
                    continue;
                if (!loadedAssemblies.ContainsKey(group.AssemblyName))
                    continue;

                for (int j = 0; j < group.Paths.Length; j++)
                {
                    if (TryAttachTextMeshPath(group.AssemblyName, group.Paths[j]))
                        attached++;
                }
            }

            return attached;
        }

        private bool TryAttachTextMeshPath(string assemblyName, string path)
        {
            GameObject go = LocalizationUtils.FindGameObjectIncludingInactive(path);
            if (go == null)
                return false;

            return TryAttachTextMeshTarget(assemblyName + "|" + path, go.GetComponent<TextMesh>(), path);
        }

        private bool TryAttachTextMeshTarget(string key, TextMesh textMesh, string path)
        {
            if (textMesh == null)
                return false;

            DirectTextMeshTranslator existing;
            if (attachedTextMeshComponents.TryGetValue(key, out existing))
            {
                if (!IsUnityObjectMissing(existing))
                    return false;

                attachedTextMeshComponents.Remove(key);
            }

            GameObject go = textMesh.gameObject;
            if (IsUnityObjectMissing(go))
                return false;

            DirectTextMeshTranslator component = go.GetComponent<DirectTextMeshTranslator>();
            if (component == null)
                component = go.AddComponent<DirectTextMeshTranslator>();

            component.Configure(textMesh, path, textMeshTranslator);
            component.TranslateNow();
            attachedTextMeshComponents[key] = component;
            return true;
        }

        private int TryAttachPowerDrillTextMesh()
        {
            if (!powerDrillAssemblyLoaded
                || textMeshTranslator == null
                || powerDrillTranslationApplied
                || powerDrillAttachAttempts >= MaxAttachAttempts)
            {
                return 0;
            }

            powerDrillAttachAttempts++;

            Type catalogueType = FindLoadedType(PowerDrillAssemblyName, PowerDrillCatalogueTypeName);
            if (catalogueType == null)
                return 0;

            if (IsUnityObjectMissing(powerDrillCatalogue))
            {
                GameObject host = GameObject.Find(PowerDrillCatalogueHostName);
                if (host == null)
                    return 0;

                powerDrillCatalogue = host.GetComponent(catalogueType) as Component;
                if (IsUnityObjectMissing(powerDrillCatalogue))
                    return 0;
            }

            GameObject product = GetFieldValue<GameObject>(powerDrillCatalogue, catalogueType, "product");
            if (IsUnityObjectMissing(product))
                return 0;

            TextMesh textMesh = product.GetComponent<TextMesh>();
            if (IsUnityObjectMissing(textMesh))
                return 0;

            // Catalogue.Start writes this source text once before the first monitor tick.
            // Reapply it here so an F8 reload can use the newly loaded dictionary.
            textMesh.text = PowerDrillOrderLine;
            bool translated = textMeshTranslator.ApplySceneText(textMesh, PowerDrillProductPath, true, true, out bool fontOnly) && !fontOnly;
            powerDrillTranslationApplied = true;
            return translated ? 1 : 0;
        }

        private int TryAttachDirtTrackUi()
        {
            if (translations == null
                || dirtTrackAttachAttempts >= MaxAttachAttempts
                || !dirtTrackAssemblyLoaded)
            {
                return 0;
            }

            dirtTrackAttachAttempts++;

            GameObject root = LocalizationUtils.FindGameObjectIncludingInactive(DirtTrackRootPath);
            if (root == null)
                return 0;

            Text[] texts = root.GetComponentsInChildren<Text>(true);
            if (texts == null || texts.Length == 0)
                return 0;

            int attached = 0;
            for (int i = 0; i < texts.Length; i++)
            {
                Text text = texts[i];
                if (text == null || text.gameObject == null)
                    continue;

                DirtTrackTextTranslator component = text.gameObject.GetComponent<DirtTrackTextTranslator>();
                if (component == null)
                {
                    component = text.gameObject.AddComponent<DirtTrackTextTranslator>();
                    attached++;
                }

                component.Configure(text, translations);
                component.TranslateNow();
            }

            dirtTrackAttached = true;
            return attached;
        }

        private int TryAttachMscModApiShopUi()
        {
            if (translations == null
                || mscModApiShopAttached
                || mscModApiShopAttachAttempts >= MaxAttachAttempts
                || !mscModApiShopAssemblyLoaded)
            {
                return 0;
            }

            mscModApiShopAttachAttempts++;

            object shopInterface = GetMscModApiShopInterface();
            if (shopInterface == null)
                return 0;

            Type shopInterfaceType = shopInterface.GetType();
            GameObject root = GetFieldValue<GameObject>(shopInterface, shopInterfaceType, "gameObject");
            if (root == null)
                return 0;

            int attached = 0;
            MscModApiShopTextTranslator component = root.GetComponent<MscModApiShopTextTranslator>();
            if (component == null)
            {
                component = root.AddComponent<MscModApiShopTextTranslator>();
                attached++;
            }

            component.Configure(shopInterface, translations);
            attached += component.AttachNow();
            mscModApiShopAttached = true;
            return attached;
        }

        private int TryAttachModsShopUi()
        {
            if (translations == null
                || modsShopAttached
                || modsShopAttachAttempts >= MaxAttachAttempts
                || !modsShopAssemblyLoaded)
            {
                return 0;
            }

            modsShopAttachAttempts++;

            MonoBehaviour[] behaviours = Resources.FindObjectsOfTypeAll<MonoBehaviour>();
            if (behaviours == null || behaviours.Length == 0)
                return 0;

            int attached = 0;
            for (int i = 0; i < behaviours.Length; i++)
            {
                MonoBehaviour behaviour = behaviours[i];
                if (behaviour == null || behaviour.gameObject == null)
                    continue;

                Type behaviourType = behaviour.GetType();
                if (!IsComponentType(behaviourType, ModsShopCartComponentName))
                    continue;

                ModsShopCartTextTranslator component = behaviour.gameObject.GetComponent<ModsShopCartTextTranslator>();
                if (component == null)
                {
                    component = behaviour.gameObject.AddComponent<ModsShopCartTextTranslator>();
                    attached++;
                }

                component.Configure(behaviour, translations);
                attached += component.AttachNow();
                modsShopAttached = true;
            }

            return attached;
        }

        private int TryAttachDeliveryJobsUi(bool includePackageInfo)
        {
            if (translations == null || !deliveryJobsAssemblyLoaded)
                return 0;

            int attached = 0;
            attached += TryAttachDeliveryJobsCanvasUi();
            attached += TryAttachDeliveryJobsSignTextMeshes();
            attached += TryHookDeliveryJobsPackagePrefab();
            if (includePackageInfo)
                attached += TranslateDeliveryJobsPackageInfoText();
            deliveryJobsAttached = deliveryJobsUiAttached && deliveryJobsSignTextAttached && deliveryJobsPackagePrefabHooked;
            return attached;
        }

        private int TryAttachDeliveryJobsCanvasUi()
        {
            if (translations == null
                || deliveryJobsUiAttached
                || deliveryJobsAttachAttempts >= MaxAttachAttempts
                || !deliveryJobsAssemblyLoaded)
            {
                return 0;
            }

            deliveryJobsAttachAttempts++;

            GameObject root = FindGameObjectByNameIncludingInactive(DeliveryJobsCanvasPath);
            if (root == null)
                return 0;

            int attached = AttachUiTextTranslators(root, translations);

            GameObject advertUi = FindDeliveryJobsAdvertUi();
            if (advertUi != null)
                attached += AttachUiTextTranslators(advertUi, translations, GetCustomFontByName(DeliveryJobsAccentFontName), true);

            deliveryJobsUiAttached = attached > 0 && advertUi != null;
            return attached;
        }

        private int TryAttachDeliveryJobsSignTextMeshes()
        {
            if (textMeshTranslator == null
                || deliveryJobsSignTextAttached
                || deliveryJobsSignAttachAttempts >= MaxAttachAttempts
                || !deliveryJobsAssemblyLoaded)
            {
                return 0;
            }

            deliveryJobsSignAttachAttempts++;

            Type signType = FindLoadedType(DeliveryJobsAssemblyName, DeliveryJobsDestinationSignComponentName);
            if (signType == null)
                return 0;

            UnityEngine.Object[] signs = UnityEngine.Object.FindObjectsOfType(signType);
            if (signs == null || signs.Length == 0)
                return 0;

            int attached = 0;
            for (int i = 0; i < signs.Length; i++)
            {
                try
                {
                    UnityEngine.Object signObject = signs[i];
                    if (IsUnityObjectMissing(signObject))
                        continue;

                    Component sign = signObject as Component;
                    if (ReferenceEquals(sign, null))
                        continue;

                    Transform transform = sign.transform;
                    if (IsUnityObjectMissing(transform) || transform.childCount == 0)
                        continue;

                    TextMesh textMesh = transform.GetChild(0).GetComponent<TextMesh>();
                    if (IsUnityObjectMissing(textMesh))
                        continue;

                    GameObject textObject = textMesh.gameObject;
                    if (IsUnityObjectMissing(textObject))
                        continue;

                    string key = DeliveryJobsDestinationSignKeyPrefix + textMesh.GetInstanceID();
                    DirectTextMeshTranslator existing;
                    if (attachedTextMeshComponents.TryGetValue(key, out existing))
                    {
                        if (!IsUnityObjectMissing(existing))
                            continue;

                        attachedTextMeshComponents.Remove(key);
                    }

                    DirectTextMeshTranslator component = textObject.GetComponent<DirectTextMeshTranslator>();
                    if (IsUnityObjectMissing(component))
                    {
                        component = textObject.AddComponent<DirectTextMeshTranslator>();
                        attached++;
                    }

                    component.Configure(textMesh, LocalizationUtils.GetGameObjectPath(textObject), textMeshTranslator);
                    component.TranslateNow();
                    attachedTextMeshComponents[key] = component;
                }
                catch (Exception ex)
                {
                    CoreConsole.Warning("[ModTextTranslator] Pulou placa do DeliveryJobs durante injeção: " + ex.Message);
                }
            }

            if (attachedTextMeshComponents.Count > 0)
                deliveryJobsSignTextAttached = HasAttachedDeliveryJobsSignText();

            return attached;
        }

        private int TryHookDeliveryJobsPackagePrefab()
        {
            if (translations == null
                || deliveryJobsPackagePrefabHooked
                || deliveryJobsPackagePrefabHookAttempts >= MaxAttachAttempts
                || !deliveryJobsAssemblyLoaded)
            {
                return 0;
            }

            deliveryJobsPackagePrefabHookAttempts++;

            Type storageType = FindLoadedType(DeliveryJobsAssemblyName, DeliveryJobsAssemblyName + ".Storage");
            if (storageType == null)
                return 0;

            FieldInfo boxesSrcField = storageType.GetField("boxesSrc", BindingFlags.Public | BindingFlags.Static);
            if (boxesSrcField == null)
                return 0;

            GameObject boxesSrc = boxesSrcField.GetValue(null) as GameObject;
            if (IsUnityObjectMissing(boxesSrc))
                return 0;

            Transform boxesTransform;
            try
            {
                boxesTransform = boxesSrc.transform;
            }
            catch (Exception)
            {
                return 0;
            }

            if (IsUnityObjectMissing(boxesTransform))
                return 0;

            DeliveryJobsPackageInfoTranslator.Configure(translations);

            int attached = 0;
            for (int i = 0; i < boxesTransform.childCount; i++)
            {
                try
                {
                    Transform child = boxesTransform.GetChild(i);
                    if (IsUnityObjectMissing(child))
                        continue;

                    GameObject childObject = child.gameObject;
                    if (IsUnityObjectMissing(childObject))
                        continue;

                    DeliveryJobsPackageInfoTranslator component =
                        childObject.GetComponent<DeliveryJobsPackageInfoTranslator>();
                    if (!IsUnityObjectMissing(component))
                        continue;

                    childObject.AddComponent<DeliveryJobsPackageInfoTranslator>();
                    attached++;
                }
                catch (Exception ex)
                {
                    CoreConsole.Warning("[ModTextTranslator] Pulou prefab de pacote do DeliveryJobs durante injeção: " + ex.Message);
                }
            }

            if (attached > 0)
                deliveryJobsPackagePrefabHooked = true;

            return attached;
        }

        private int TranslateDeliveryJobsPackageInfoText()
        {
            if (translations == null
                || !deliveryJobsAssemblyLoaded)
            {
                return 0;
            }

            Type packageType = FindLoadedType(DeliveryJobsAssemblyName, DeliveryJobsPackageComponentName);
            if (packageType == null)
                return 0;

            UnityEngine.Object[] packages = UnityEngine.Object.FindObjectsOfType(packageType);
            if (packages == null || packages.Length == 0)
                return 0;

            int translatedCount = 0;
            for (int i = 0; i < packages.Length; i++)
            {
                UnityEngine.Object packageObject = packages[i];
                if (IsUnityObjectMissing(packageObject))
                    continue;

                Component package = packageObject as Component;
                if (ReferenceEquals(package, null))
                    continue;

                try
                {
                    TextMesh additionalInfo = GetFieldValue<TextMesh>(package, packageType, "additionalInfo");
                    if (ReferenceEquals(additionalInfo, null) || IsUnityObjectMissing(additionalInfo))
                        continue;

                    Transform packageTransform = package.transform;
                    if (!ShouldTranslateDeliveryJobsPackageInfoText(additionalInfo))
                    {
                        AdjustDeliveryJobsPackageInfoLayout(additionalInfo, packageTransform);
                        continue;
                    }

                    if (TranslateDeliveryJobsPackageInfoText(additionalInfo))
                    {
                        AdjustDeliveryJobsPackageInfoLayout(additionalInfo, packageTransform);
                        translatedCount++;
                    }
                }
                catch (Exception ex)
                {
                    CoreConsole.Warning("[ModTextTranslator] Pulou pacote do DeliveryJobs durante tradução: " + ex.Message);
                }
            }

            return translatedCount;
        }

        private static bool ShouldTranslateDeliveryJobsPackageInfoText(TextMesh textMesh)
        {
            if (IsUnityObjectMissing(textMesh))
                return false;

            string current = textMesh.text;
            if (string.IsNullOrEmpty(current) || current == "----")
                return false;

            return current.IndexOf("Mailbox", StringComparison.OrdinalIgnoreCase) >= 0
                || current.IndexOf("Fragille", StringComparison.OrdinalIgnoreCase) >= 0
                || current.IndexOf("Fragile", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private bool TranslateDeliveryJobsPackageInfoText(TextMesh textMesh)
        {
            return TranslateDeliveryJobsPackageInfoText(textMesh, translations);
        }

        private static bool TranslateDeliveryJobsPackageInfoText(TextMesh textMesh, TranslationDictionary translations)
        {
            if (translations == null || IsUnityObjectMissing(textMesh))
                return false;

            GameObject textObject;
            try
            {
                textObject = textMesh.gameObject;
            }
            catch (Exception)
            {
                return false;
            }

            if (IsUnityObjectMissing(textObject))
                return false;

            string current = textMesh.text ?? string.Empty;
            string translated = TranslateDeliveryJobsPackageInfoLines(
                current,
                LocalizationUtils.GetGameObjectPath(textObject),
                translations);
            if (translated == current)
                return false;

            textMesh.text = translated;
            return true;
        }

        private void AdjustDeliveryJobsPackageInfoLayout(TextMesh textMesh, Transform packageTransform)
        {
            if (IsUnityObjectMissing(textMesh))
                return;

            int instanceId = textMesh.GetInstanceID();
            float baseCharacterSize;
            if (!deliveryJobsPackageInfoBaseCharacterSizes.TryGetValue(instanceId, out baseCharacterSize))
            {
                baseCharacterSize = textMesh.characterSize;
                deliveryJobsPackageInfoBaseCharacterSizes[instanceId] = baseCharacterSize;
            }

            if (packageTransform != null && packageTransform.parent != null)
            {
                textMesh.characterSize = baseCharacterSize;
                return;
            }

            int longestLineLength = GetLongestPlainLineLength(textMesh.text);
            float scale = 1f;
            if (longestLineLength > 18)
                scale = Mathf.Max(0.62f, 18f / longestLineLength);

            textMesh.characterSize = baseCharacterSize * scale;
        }

        private static int GetLongestPlainLineLength(string text)
        {
            if (string.IsNullOrEmpty(text))
                return 0;

            int longest = 0;
            int current = 0;
            bool insideTag = false;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (c == '<')
                {
                    insideTag = true;
                    continue;
                }
                if (c == '>')
                {
                    insideTag = false;
                    continue;
                }
                if (insideTag || c == '\r')
                    continue;
                if (c == '\n')
                {
                    if (current > longest)
                        longest = current;
                    current = 0;
                    continue;
                }

                current++;
            }

            return current > longest ? current : longest;
        }

        private static string TranslateDeliveryJobsPackageInfoLines(
            string text,
            string path,
            TranslationDictionary translations)
        {
            if (string.IsNullOrEmpty(text))
                return text;

            string[] lines = text.Split('\n');
            bool changed = false;

            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i].Replace("\r", string.Empty);
                if (line.Length == 0)
                    continue;

                string translated;
                if (!translations.TryGetExact(line, out translated))
                    translated = translations.TryMatchPattern(line, path);

                if (translated == null || translated == line)
                    continue;

                lines[i] = translated;
                changed = true;
            }

            return changed ? string.Join("\n", lines) : text;
        }

        private bool IsCurrentlyComplete()
        {
            bool textMeshComplete = activeTextMeshTargetCount == 0
                || CountLiveAttachedTextMeshes() >= activeTextMeshTargetCount
                || textMeshAttachAttempts >= MaxAttachAttempts;

            bool dirtTrackComplete = !dirtTrackAssemblyLoaded
                || dirtTrackAttached
                || dirtTrackAttachAttempts >= MaxAttachAttempts;

            bool modsShopComplete = !modsShopAssemblyLoaded
                || modsShopAttached
                || modsShopAttachAttempts >= MaxAttachAttempts;

            bool mscModApiShopComplete = !mscModApiShopAssemblyLoaded
                || mscModApiShopAttached
                || mscModApiShopAttachAttempts >= MaxAttachAttempts;

            bool deliveryJobsUiComplete = deliveryJobsUiAttached
                || deliveryJobsAttachAttempts >= MaxAttachAttempts;

            bool deliveryJobsSignTextComplete = deliveryJobsSignTextAttached
                || deliveryJobsSignAttachAttempts >= MaxAttachAttempts;

            bool deliveryJobsPackagePrefabComplete = deliveryJobsPackagePrefabHooked
                || deliveryJobsPackagePrefabHookAttempts >= MaxAttachAttempts;

            bool deliveryJobsComplete = !deliveryJobsAssemblyLoaded
                || (deliveryJobsUiComplete && deliveryJobsSignTextComplete && deliveryJobsPackagePrefabComplete);
            bool powerDrillComplete = !powerDrillAssemblyLoaded
                || powerDrillTranslationApplied
                || powerDrillAttachAttempts >= MaxAttachAttempts;

            return textMeshComplete
                && powerDrillComplete
                && dirtTrackComplete
                && mscModApiShopComplete
                && modsShopComplete
                && deliveryJobsComplete;
        }

        private void RefreshActiveModState(string sceneName)
        {
            activeTextMeshTargetCount = CountActiveTextMeshTargets(sceneName);
            dirtTrackAssemblyLoaded = sceneName == "GAME" && loadedAssemblies.ContainsKey(DirtTrackAssemblyName);
            mscModApiShopAssemblyLoaded = sceneName == "GAME"
                && loadedAssemblies.ContainsKey(MscModApiAssemblyName)
                && loadedAssemblies.ContainsKey(SatsumaTurboChargerAssemblyName);
            modsShopAssemblyLoaded = sceneName == "GAME" && loadedAssemblies.ContainsKey(ModsShopAssemblyName);
            deliveryJobsAssemblyLoaded = sceneName == "GAME" && loadedAssemblies.ContainsKey(DeliveryJobsAssemblyName);
            powerDrillAssemblyLoaded = sceneName == "GAME" && loadedAssemblies.ContainsKey(PowerDrillAssemblyName);
            hasSupportedModAssemblyLoaded = activeTextMeshTargetCount > 0
                || powerDrillAssemblyLoaded
                || dirtTrackAssemblyLoaded
                || mscModApiShopAssemblyLoaded
                || modsShopAssemblyLoaded
                || deliveryJobsAssemblyLoaded;
        }

        private int CountLiveAttachedTextMeshes()
        {
            int count = 0;
            foreach (KeyValuePair<string, DirectTextMeshTranslator> pair in attachedTextMeshComponents)
            {
                if (!IsUnityObjectMissing(pair.Value))
                    count++;
            }

            return count;
        }

        private int CountActiveTextMeshTargets(string sceneName)
        {
            int count = 0;
            for (int i = 0; i < TextMeshGroups.Length; i++)
            {
                TextMeshGroup group = TextMeshGroups[i];
                if (group.SceneName != sceneName)
                    continue;
                if (loadedAssemblies.ContainsKey(group.AssemblyName))
                    count += group.Paths.Length;
            }

            return count;
        }

        // Assemblies stay loaded for the lifetime of the AppDomain. Mods can still
        // load dependencies between the menu, GAME and the last attachment retry.
        private void RefreshLoadedAssemblies()
        {
            Assembly[] assemblies = AppDomain.CurrentDomain.GetAssemblies();
            if (assemblyCount == assemblies.Length)
                return;

            loadedAssemblies.Clear();
            for (int i = 0; i < assemblies.Length; i++)
            {
                Assembly assembly = assemblies[i];
                string name = assembly.GetName().Name;
                if (!string.IsNullOrEmpty(name) && !loadedAssemblies.ContainsKey(name))
                    loadedAssemblies.Add(name, assembly);
            }
            assemblyCount = assemblies.Length;
        }

        private bool HasAttachedDeliveryJobsSignText()
        {
            foreach (KeyValuePair<string, DirectTextMeshTranslator> pair in attachedTextMeshComponents)
            {
                if (pair.Key.StartsWith(DeliveryJobsDestinationSignKeyPrefix, StringComparison.Ordinal)
                    && !IsUnityObjectMissing(pair.Value))
                {
                    return true;
                }
            }

            return false;
        }

        public sealed class DirectTextMeshTranslator : MonoBehaviour
        {
            private TextMesh target;
            private string path;
            private TextMeshTranslator translator;
            private string lastSourceText;
            private string lastTranslatedText;

            public void Configure(TextMesh target, string path, TextMeshTranslator translator)
            {
                this.target = target;
                this.path = path;
                this.translator = translator;
                lastSourceText = null;
                lastTranslatedText = null;
            }

            private void OnEnable()
            {
                TranslateNow();
            }

            private void LateUpdate()
            {
                TranslateNow();
            }

            public void TranslateNow()
            {
                try
                {
                    if (IsUnityObjectMissing(target) || translator == null)
                        return;

                    string current = target.text;
                    if (string.IsNullOrEmpty(current))
                    {
                        lastSourceText = current;
                        lastTranslatedText = current;
                        return;
                    }

                    if (current == lastTranslatedText)
                        return;

                    if (current == lastSourceText && lastTranslatedText != null)
                    {
                        target.text = lastTranslatedText;
                        return;
                    }

                    translator.ApplySceneText(target, path, true, true, out _);
                    lastSourceText = current;
                    lastTranslatedText = target.text;
                }
                catch (Exception ex)
                {
                    CoreConsole.Warning("[ModTextTranslator] Falha ao traduzir " + path + ": " + ex.Message);
                }
            }
        }

        public sealed class DeliveryJobsPackageInfoTranslator : MonoBehaviour
        {
            private static TranslationDictionary translations;

            public static void Configure(TranslationDictionary activeTranslations)
            {
                translations = activeTranslations;
            }

            private IEnumerator Start()
            {
                yield return null;
                TranslateNow();
            }

            private void TranslateNow()
            {
                try
                {
                    if (translations == null)
                        return;

                    TextMesh additionalInfo = ResolveAdditionalInfo();
                    if (IsUnityObjectMissing(additionalInfo) || !ShouldTranslateDeliveryJobsPackageInfoText(additionalInfo))
                        return;

                    TranslateDeliveryJobsPackageInfoText(additionalInfo, translations);
                }
                catch (Exception ex)
                {
                    CoreConsole.Warning("[ModTextTranslator] Falha ao traduzir etiqueta do DeliveryJobs: " + ex.Message);
                }
            }

            private TextMesh ResolveAdditionalInfo()
            {
                MonoBehaviour[] behaviours = GetComponents<MonoBehaviour>();
                for (int i = 0; i < behaviours.Length; i++)
                {
                    MonoBehaviour behaviour = behaviours[i];
                    if (behaviour == null)
                        continue;

                    Type type = behaviour.GetType();
                    if (!IsComponentType(type, DeliveryJobsPackageComponentName))
                        continue;

                    return GetFieldValue<TextMesh>(behaviour, type, "additionalInfo");
                }

                return null;
            }
        }

        public sealed class DirtTrackTextTranslator : MonoBehaviour
        {
            private Text target;
            private TranslationDictionary translations;
            private Font fallbackFont;
            private bool fallbackOnlyForNonAscii;
            private Font originalFont;
            private bool hasOriginalFont;
            private bool preventLineWrap;
            private string lastSource;
            private string lastText;
            private int lastRevision;

            public void Configure(Text target, TranslationDictionary translations)
            {
                Configure(target, translations, null, false);
            }

            public void Configure(Text target, TranslationDictionary translations, Font fallbackFont, bool fallbackOnlyForNonAscii)
            {
                if (this.target != target || this.translations != translations)
                {
                    this.target = target;
                    this.translations = translations;
                    lastSource = lastText = null;
                    preventLineWrap = IsDirtTrackMessage(target);
                }
                this.fallbackFont = fallbackFont;
                this.fallbackOnlyForNonAscii = fallbackOnlyForNonAscii;
                if (!hasOriginalFont && target != null)
                {
                    originalFont = target.font;
                    hasOriginalFont = true;
                }
            }

            private void OnEnable()
            {
                TranslateNow();
            }

            private void LateUpdate()
            {
                TranslateNow();
            }

            public void TranslateNow()
            {
                if (target == null || translations == null)
                    return;

                string current = target.text;
                if (string.IsNullOrEmpty(current))
                {
                    lastSource = lastText = null;
                    return;
                }

                // Shops may write the same source every frame. Keep that source
                // so F8 can translate it again even when the old result is visible.
                if (current != lastText || lastRevision != translations.Revision)
                {
                    string source = current == lastText ? lastSource : current;
                    if (source != lastSource || lastRevision != translations.Revision)
                    {
                        lastSource = source;
                        lastText = TranslateUiText(source, target, translations) ?? source;
                        lastRevision = translations.Revision;
                    }
                    if (current != lastText)
                        target.text = lastText;
                }

                ApplyFallbackFontIfNeeded(target, fallbackFont, fallbackOnlyForNonAscii, originalFont, hasOriginalFont);
                if (preventLineWrap)
                {
                    if (target.horizontalOverflow != HorizontalWrapMode.Overflow)
                        target.horizontalOverflow = HorizontalWrapMode.Overflow;
                    if (target.verticalOverflow != VerticalWrapMode.Overflow)
                        target.verticalOverflow = VerticalWrapMode.Overflow;
                }
            }
        }

        public sealed class ModsShopCartTextTranslator : MonoBehaviour
        {
            private MonoBehaviour cart;
            private TranslationDictionary translations;
            private GameObject uiRoot;
            private GameObject listView;
            private GameObject cartItemPrefab;
            private Text priceText;

            public void Configure(MonoBehaviour cart, TranslationDictionary translations)
            {
                this.cart = cart;
                this.translations = translations;
            }

            public int AttachNow()
            {
                ResolveFields();

                int attached = 0;
                attached += AttachUiTextTranslator(priceText, translations) ? 1 : 0;
                attached += AttachUiTextTranslators(uiRoot, translations);
                attached += AttachUiTextTranslators(cartItemPrefab, translations);
                attached += AttachUiTextTranslators(listView, translations);
                return attached;
            }

            private void LateUpdate()
            {
                if (cart == null || translations == null)
                    return;

                if (uiRoot == null || listView == null || priceText == null)
                    ResolveFields();

                if (uiRoot == null || !uiRoot.activeInHierarchy)
                    return;

                AttachUiTextTranslator(priceText, translations);
                AttachUiTextTranslators(listView, translations);
            }

            private void ResolveFields()
            {
                if (cart == null)
                    return;

                Type type = cart.GetType();
                uiRoot = GetFieldValue<GameObject>(cart, type, "ui");
                listView = GetFieldValue<GameObject>(cart, type, "listView");
                cartItemPrefab = GetFieldValue<GameObject>(cart, type, "cartItem");
                priceText = GetFieldValue<Text>(cart, type, "priceText");
            }
        }

        public sealed class MscModApiShopTextTranslator : MonoBehaviour
        {
            private object shopInterface;
            private Type shopInterfaceType;
            private TranslationDictionary translations;
            private GameObject root;
            private GameObject partsPanel;
            private GameObject modsPanel;
            private GameObject cartPanel;
            private GameObject partsList;
            private GameObject modsList;
            private GameObject cartList;
            private Text btnBuyTextComp;
            private Text moneyComp;
            private Text totalCostComp;

            public void Configure(object shopInterface, TranslationDictionary translations)
            {
                this.shopInterface = shopInterface;
                this.translations = translations;
                shopInterfaceType = shopInterface != null ? shopInterface.GetType() : null;
            }

            public int AttachNow()
            {
                ResolveFields();

                int attached = 0;
                attached += AttachUiTextTranslators(root, translations);
                attached += AttachUiTextTranslators(partsPanel, translations);
                attached += AttachUiTextTranslators(modsPanel, translations);
                attached += AttachUiTextTranslators(cartPanel, translations);
                attached += AttachUiTextTranslators(partsList, translations);
                attached += AttachUiTextTranslators(modsList, translations);
                attached += AttachUiTextTranslators(cartList, translations);
                attached += AttachUiTextTranslator(btnBuyTextComp, translations) ? 1 : 0;
                attached += AttachUiTextTranslator(moneyComp, translations) ? 1 : 0;
                attached += AttachUiTextTranslator(totalCostComp, translations) ? 1 : 0;
                return attached;
            }

            private void LateUpdate()
            {
                if (shopInterface == null || translations == null)
                    return;

                if (root == null || partsList == null || modsList == null || cartList == null)
                    ResolveFields();

                if (root == null || !root.activeInHierarchy)
                    return;

                AttachUiTextTranslators(partsList, translations);
                AttachUiTextTranslators(modsList, translations);
                AttachUiTextTranslators(cartList, translations);
                AttachUiTextTranslator(btnBuyTextComp, translations);
                AttachUiTextTranslator(moneyComp, translations);
                AttachUiTextTranslator(totalCostComp, translations);
            }

            private void ResolveFields()
            {
                if (shopInterface == null)
                    return;

                if (shopInterfaceType == null)
                    shopInterfaceType = shopInterface.GetType();

                root = GetFieldValue<GameObject>(shopInterface, shopInterfaceType, "gameObject");
                partsPanel = GetFieldValue<GameObject>(shopInterface, shopInterfaceType, "partsPanel");
                modsPanel = GetFieldValue<GameObject>(shopInterface, shopInterfaceType, "modsPanel");
                cartPanel = GetFieldValue<GameObject>(shopInterface, shopInterfaceType, "cartPanel");
                partsList = GetFieldValue<GameObject>(shopInterface, shopInterfaceType, "partsList");
                modsList = GetFieldValue<GameObject>(shopInterface, shopInterfaceType, "modsList");
                cartList = GetFieldValue<GameObject>(shopInterface, shopInterfaceType, "cartList");
                btnBuyTextComp = GetFieldValue<Text>(shopInterface, shopInterfaceType, "btnBuyTextComp");
                moneyComp = GetFieldValue<Text>(shopInterface, shopInterfaceType, "moneyComp");
                totalCostComp = GetFieldValue<Text>(shopInterface, shopInterfaceType, "totalCostComp");
            }
        }

        private static string TranslateUiText(string current, Text text, TranslationDictionary translations)
        {
            string translated;
            if (translations.TryGetExact(current, out translated))
                return translated;

            string path = GetPath(text);
            if (current.IndexOf('\n') >= 0)
            {
                translated = TryTranslateUiTextByLines(current, path, translations);
                if (translated != null)
                    return translated;

                return null;
            }

            translated = TryTranslateUiLine(current, path, translations);
            if (translated != null)
                return translated;

            translated = TryTranslateRichQuantity(current, path, translations);
            if (translated != null)
                return translated;

            return null;
        }

        private static string TryTranslateUiTextByLines(string current, string path, TranslationDictionary translations)
        {
            if (string.IsNullOrEmpty(current) || current.IndexOf('\n') < 0)
                return null;

            string[] lines = current.Split('\n');
            bool changed = false;

            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i].Replace("\r", string.Empty);
                string translated = TryTranslateUiLine(line, path, translations);

                if (translated == null || translated == line)
                    continue;

                lines[i] = translated;
                changed = true;
            }

            return changed ? string.Join("\n", lines) : null;
        }

        private static string TryTranslateUiLine(string line, string path, TranslationDictionary translations)
        {
            if (string.IsNullOrEmpty(line) || translations == null)
                return null;

            string translated;
            if (translations.TryGetExact(line, out translated))
                return translated;

            translated = TryTranslateColonPrefix(line, translations);
            if (translated != null)
                return translated;

            return translations.TryMatchPattern(line, path);
        }

        private static string TryTranslateColonPrefix(string line, TranslationDictionary translations)
        {
            int colonIndex = line.IndexOf(':');
            if (colonIndex <= 0)
                return null;

            string prefix = line.Substring(0, colonIndex).TrimEnd();
            if (string.IsNullOrEmpty(prefix))
                return null;

            string translatedPrefix;
            if (!translations.TryGetExact(prefix, out translatedPrefix)
                || string.IsNullOrEmpty(translatedPrefix)
                || translatedPrefix == prefix)
            {
                return null;
            }

            return translatedPrefix + line.Substring(colonIndex);
        }

        private static string TryTranslateRichQuantity(string current, string path, TranslationDictionary translations)
        {
            const string quantityMarker = " <color=yellow>x";
            const string colorClose = "</color>";

            if (string.IsNullOrEmpty(current) || !current.EndsWith(colorClose))
                return null;

            int markerIndex = current.LastIndexOf(quantityMarker);
            if (markerIndex <= 0)
                return null;

            string itemName = current.Substring(0, markerIndex);
            string suffix = current.Substring(markerIndex);
            string translatedName;
            if (translations.TryGetExact(itemName, out translatedName))
                return translatedName + suffix;

            translatedName = translations.TryMatchPattern(itemName, path);
            if (translatedName != null)
                return translatedName + suffix;

            return null;
        }

        private static bool AttachUiTextTranslator(Text text, TranslationDictionary translations)
        {
            return AttachUiTextTranslator(text, translations, null, false);
        }

        private static bool AttachUiTextTranslator(Text text, TranslationDictionary translations, Font fallbackFont, bool fallbackOnlyForNonAscii)
        {
            if (text == null || text.gameObject == null || translations == null)
                return false;

            bool created = false;
            DirtTrackTextTranslator component = text.gameObject.GetComponent<DirtTrackTextTranslator>();
            if (component == null)
            {
                component = text.gameObject.AddComponent<DirtTrackTextTranslator>();
                created = true;
            }

            component.Configure(text, translations, fallbackFont, fallbackOnlyForNonAscii);
            component.TranslateNow();
            return created;
        }

        private static int AttachUiTextTranslators(GameObject root, TranslationDictionary translations)
        {
            return AttachUiTextTranslators(root, translations, null, false);
        }

        private static int AttachUiTextTranslators(GameObject root, TranslationDictionary translations, Font fallbackFont, bool fallbackOnlyForNonAscii)
        {
            if (root == null || translations == null)
                return 0;

            Text[] texts = root.GetComponentsInChildren<Text>(true);
            if (texts == null || texts.Length == 0)
                return 0;

            int attached = 0;
            for (int i = 0; i < texts.Length; i++)
            {
                if (AttachUiTextTranslator(texts[i], translations, fallbackFont, fallbackOnlyForNonAscii))
                    attached++;
            }

            return attached;
        }

        private Font GetCustomFontByName(string fontName)
        {
            if (string.IsNullOrEmpty(fontName) || customFonts == null)
                return null;

            Font font;
            if (customFonts.TryGetValue(fontName, out font) && font != null)
                return font;

            foreach (KeyValuePair<string, Font> pair in customFonts)
            {
                if (pair.Value != null && pair.Value.name == fontName)
                    return pair.Value;
            }

            return null;
        }

        private static T GetFieldValue<T>(object target, Type type, string fieldName) where T : class
        {
            if (target == null || type == null)
                return null;

            FieldInfo field = type.GetField(fieldName, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (field == null)
                return null;

            return field.GetValue(target) as T;
        }

        private static bool IsComponentType(Type type, string expectedFullName)
        {
            return type != null && string.Equals(type.FullName, expectedFullName, StringComparison.Ordinal);
        }

        private object GetMscModApiShopInterface()
        {
            Type shopType = FindLoadedType(MscModApiAssemblyName, MscModApiShopTypeName);
            if (shopType == null)
                return null;

            FieldInfo field = shopType.GetField("shopInterface", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            if (field == null)
                return null;

            return field.GetValue(null);
        }

        private Type FindLoadedType(string assemblyName, string fullName)
        {
            return loadedAssemblies.TryGetValue(assemblyName, out Assembly assembly)
                ? assembly.GetType(fullName, false)
                : null;
        }

        private static GameObject FindGameObjectByNameIncludingInactive(string name)
        {
            if (string.IsNullOrEmpty(name))
                return null;

            GameObject[] objects = Resources.FindObjectsOfTypeAll<GameObject>();
            for (int i = 0; i < objects.Length; i++)
            {
                try
                {
                    GameObject go = objects[i];
                    if (!IsUnityObjectMissing(go) && go.name == name)
                        return go;
                }
                catch (Exception)
                {
                }
            }

            return null;
        }

        private GameObject FindDeliveryJobsAdvertUi()
        {
            Type jobMapType = FindLoadedType(DeliveryJobsAssemblyName, DeliveryJobsJobMapComponentName);
            if (jobMapType == null)
                return null;

            UnityEngine.Object[] jobMaps = UnityEngine.Object.FindObjectsOfType(jobMapType);
            if (jobMaps == null || jobMaps.Length == 0)
                return null;

            for (int i = 0; i < jobMaps.Length; i++)
            {
                UnityEngine.Object jobMapObject = jobMaps[i];
                if (IsUnityObjectMissing(jobMapObject))
                    continue;

                try
                {
                    GameObject advertUi = GetFieldValue<GameObject>(jobMapObject, jobMapType, "advertJobUI");
                    if (!IsUnityObjectMissing(advertUi))
                        return advertUi;
                }
                catch (Exception)
                {
                }
            }

            return null;
        }

        private static bool IsUnityObjectMissing(UnityEngine.Object obj)
        {
            if (ReferenceEquals(obj, null))
                return true;

            try
            {
                obj.GetInstanceID();
                return false;
            }
            catch (Exception)
            {
                return true;
            }
        }

        private static void ApplyFallbackFontIfNeeded(Text text, Font fallbackFont, bool onlyForNonAscii, Font originalFont, bool hasOriginalFont)
        {
            if (text == null || fallbackFont == null)
                return;

            bool shouldUseFallback = true;
            if (onlyForNonAscii && !ContainsNonAscii(text.text))
                shouldUseFallback = false;

            if (!shouldUseFallback)
            {
                if (hasOriginalFont && originalFont != null && text.font == fallbackFont)
                    text.font = originalFont;
                return;
            }

            if (text.font != fallbackFont)
                text.font = fallbackFont;
        }

        private static bool ContainsNonAscii(string text)
        {
            if (string.IsNullOrEmpty(text))
                return false;

            for (int i = 0; i < text.Length; i++)
            {
                if (text[i] > 127)
                    return true;
            }

            return false;
        }

        private static bool IsDirtTrackMessage(Text text)
        {
            if (text == null) return false;
            if (IsMessageName(text.gameObject.name)) return true;
            Transform parent = text.transform.parent;
            return parent != null && IsMessageName(parent.name);
        }

        private static bool IsMessageName(string name)
        {
            return name == "Message" || name == "Message header" || name == "Message footer";
        }

        private static string GetPath(Text text)
        {
            if (text == null)
                return string.Empty;

            Transform current = text.transform;
            string path = current.name;
            while (current.parent != null)
            {
                current = current.parent;
                path = current.name + "/" + path;
            }

            return path;
        }
    }
}
