# AGENTS.md

This file provides guidance to AI agents when working with code in this repository.

## Project

MSCLoader mod for **My Winter Car** (Unity 5.0.0f4 + PlayMaker FSM). The Brazilian Portuguese pack lives in `dist/Assets/MWC_Localization_Core_BR/`. MSCLoader uses the mod ID `MWC_Localization_Core_BR` to resolve `Mods/Assets/MWC_Localization_Core_BR/`, including any optional `fonts.unity3d` bundle.

End-user docs (translation file formats, position adjustment syntax, F8 reload workflow) live in [README.md](README.md). This file covers the runtime architecture and the moving parts that aren't obvious from the file tree.

## Build

```sh
dotnet build MWC_Localization_Core.csproj -c Release
dotnet build MWC_Localization_Core.csproj -c Debug -p:InstallMod=false
```

- Use .NET SDK 9+ on Linux or Windows, or Visual Studio 2022 17.12+ on Windows. NuGet restores the .NET Framework 3.5 reference assemblies. C# 13 syntax is supported, but BCL APIs must work with Unity Full v3.5.
- [Directory.Build.props](Directory.Build.props) resolves `GameDir` from the command line, `MWC_GAME_DIR`, or Steam paths. It must point to `mywintercar_Data/Managed` with the game and MSCLoader DLLs. The optional [build.ps1](build.ps1) also searches `libraryfolders.vdf` and App ID 4164420.
- [MWC_Localization_Core.csproj](MWC_Localization_Core.csproj) stages the DLL in `dist/` after Build. Unless `InstallMod=false`, it backs up changed DLLs and installs into `GameModsDir` (defaults to the game's Mods folder, override with `MWC_MODS_DIR`) and optional `MSCMODSFOLDER` / `MWCMODSFOLDER`. Debug installs the PDB and runs a present `debug.bat` on Windows.
- PowerShell 7 or Windows PowerShell 5.1 can run `./build.ps1 -NoInstall` or `./publish.ps1 -PackageOnly`. Packaging builds Release without installing. Use `-PackageOnly` for local checks without contacting NexusMods.
- The mod's `.csproj` lists compiled files explicitly. Add new source files to that list.
- Verify the asset bundle, PlayMaker injection, Harmony patches, scene changes and rendering in the game.

## Runtime architecture

### MSCLoader lifecycle wiring

[MWC_Localization_Core.cs](MWC_Localization_Core.cs) registers callbacks in `ModSetup()`. Keep that method logic-free.

| Callback | When | Responsibility |
|---|---|---|
| `Mod_Settings` | once, settings UI build | F8 keybind, optional texture and subtitle settings and logging |
| `Mod_SettingsLoaded` | after settings load | Refresh the key label and subtitle settings |
| `Mod_OnMenuLoad` | each MainMenu enter | Load the pack and fonts, build the surface list and run the MainMenu passes |
| `Mod_PreLoad` | before other mods modify textures | Capture original texture targets when appropriate |
| `Mod_PostLoad` | once after GAME loads | Translate scene, run initial passes for GAME, spawn the `MWC_LateUpdateHandler` GameObject |
| `Mod_Update` | every frame | Handle F8, scene transitions and early translation passes |

**Important:** `LateUpdate` and `FixedUpdate` declared on a `Mod` subclass do **not** auto-run. Continuous per-frame work is delegated to [LateUpdateHandler.cs](LateUpdateHandler.cs), a `MonoBehaviour` hosted on a created GameObject `MWC_LateUpdateHandler`. This MonoBehaviour is destroyed and recreated on every scene change.

### Why LateUpdate matters

The game rebuilds TextMesh content, FSM string values, and ArrayList contents during its own `Update()`. Patching during MSCLoader's `Update` callback frequently gets overwritten the same frame. `LateUpdateHandler.LateUpdate` runs after all `Update` calls, so monitor/translate work there is stable. The `Mod_Update` callback is reserved for input and scene-transition bookkeeping.

### Surface abstraction

The main class coordinates a `List<ITranslationSurface>` through [TranslationSurface.cs](TranslationSurface.cs). `InitializeSurfaces` provides the prepared teletext and subtitle data through the shared context. The main scene scan calls `TextMeshTranslator` separately.

```csharp
ctx = new TranslationContext(translations, customFonts, config, translator, assetsFolder);
foreach (var s in surfaces) s.Initialize(ctx);
foreach (var s in surfaces) s.InitialPass();          // on scene load + F8 reload
// LateUpdateHandler iterates surfaces and calls s.MonitorTick(dt) at each surface's Cadence
foreach (var s in surfaces) s.Reset();                // scene change
foreach (var s in surfaces) s.ClearTranslations();    // F8: after validation, before applying new data
```

Each surface declares its `SurfaceCadence`. The polling intervals live in [LocalizationConstants.cs](LocalizationConstants.cs).

| Cadence | Interval | Used by |
|---|---|---|
| `PerFrame` | every LateUpdate | Active expanded subtitles and the short delay for optional mod textures |
| `Fast` | `FSM_SOURCE_POLL_INTERVAL` (5 s) | Unresolved integrations in `ModTextTranslator` |
| `Slow` | `ARRAY_MONITOR_INTERVAL` (4 s), staggered | `FsmGuiTranslator`, `FsmArrayTranslator`, `ArrayListProxyHandler`, `HashTableProxyHandler` |
| `OncePerScene` | initial passes only | `FsmTextHook` and texture replacement when mod textures are disabled |

Consecutive `Slow` surfaces start `ARRAY_MONITOR_STEP_INTERVAL` (1 s) apart. Completed surfaces retire. A pending HUD layout request can wake the scheduler for one frame.

### Translation pipeline

[TranslationPack.Load](TranslationPack.cs) prepares independent dictionaries, configuration, teletext entries, loaded file names and optional subtitle data. `ReadPack` in [MWC_Localization_Core.cs](MWC_Localization_Core.cs) also checks the font mappings against the Unity bundle.

1. [LocalizationConfig.cs](LocalizationConfig.cs) loads `config.txt` metadata, `[FONTS]` and `[POSITION_ADJUSTMENTS]`. Numeric fields use `NumberStyles.Float` with invariant culture. Reject non-finite values and malformed conditions, including a bad clause in an `&` expression. [TextAdjustment.cs](TextAdjustment.cs) records original state for restoration. The first matching TextMesh rule wins.
2. [TranslationFileParser.cs](TranslationFileParser.cs) loads UTF-8 text. `#` and `//` begin comment lines. Split on the first unescaped `=`. Decode `\=` and `\n` on both sides before normalizing exact keys with `LocalizationUtils.FormatUpperKey`. This removes spaces, tabs, CR and LF and uppercases invariantly. Preserve significant whitespace in translation values.
3. The global files load in order `translate_msc.txt`, `translate.txt`, `translate_mod.txt`. The main file overrides MSC. The mod file only adds missing exact keys and distinct source patterns. For duplicate keys and identical patterns, prefer `translate.txt`, then `translate_msc.txt`, then `translate_mod.txt`. Keep the load order so specific mod patterns can match before broader base patterns. The main file and config are required. A previously loaded optional text file disappearing on F8 is also an error.
4. `translate_magazine.txt` registers a scoped dictionary. The loader derives the scoped price and phone fragments from `PHONE`. `translate_teletext.txt` requires section headers. Its sections merge into one teletext dictionary, with multiline keys processed by `NormalizeMultiLineKey`. `FsmArrayTranslator` tries this table before global exact lookup. Single-line teletext patterns join the global pattern set last.
5. [TranslationPattern.cs](TranslationPattern.cs) compiles source and target with one placeholder parser. The source declares sequential captures `{0}` through at most `{19}` with literal separators. The target can reorder, repeat or omit captures. `FsmPatternWithTranslation` translates captured values using the caller's scope. `FsmPattern` supports a fixed output. `CustomHandler` delegates are code-only. [TranslationDictionary.cs](TranslationDictionary.cs) orders patterns by file priority, then descending literal length, then descending source line. It caches candidate lists by first character.
6. A single-slot pattern may supply literals to targeted `BuildString` actions. `TryGetBuildStringPiece` checks scoped entries, derived fragments and global entries in that order. Never insert derived pieces into global exact lookups. For example, the fragment `left` from a quantity pattern must leave the `LEFT` control label intact.
7. `SubtitleData.Parse` in [TranslationPack.cs](TranslationPack.cs) groups timed `CLIP` and `OBJECT` records, validates nonnegative finite times, sorts by timestamp and collects `OVERHEAD` targets. The game prepares subtitles when enabled.

### Where translations get applied

Each row below corresponds to one `ITranslationSurface`.

| Surface | What it patches | Cadence |
|---|---|---|
| [FsmGuiTranslator.cs](FsmGuiTranslator.cs) | Injects translation actions into HUD states. Part name layout runs once after pending subtitle changes. | Slow until resolved |
| [FsmArrayTranslator.cs](FsmArrayTranslator.cs) | Teletext news pages + TV chat: at scene init, splices a custom `FsmStateAction` into every PlayMaker state right after each `SplitTextToArrayList` action; the injected action translates the just-populated `_arrayList` in place before any reader sees it. Lookup chain is `translate_teletext.txt` first, then the global `TranslationDictionary` as fallback. Also translates already-populated proxies (chat's `All` pool) in the same pass. Retires once every tracked path has been processed. | Slow |
| [ArrayListProxyHandler.cs](ArrayListProxyHandler.cs) | `PlayMakerArrayListProxy._arrayList` for hardcoded paths (HUD days, magazine keyword pools, tire pics). Also applies fonts to TextMeshes under known parent paths. | Slow |
| [HashTableProxyHandler.cs](HashTableProxyHandler.cs) | `PlayMakerHashTableProxy` (`KeywordsFI`/`KeywordsEN`): live hashtable + snapshot + `preFillStringList` via reflection | Slow |
| [FsmTextHook.cs](FsmTextHook.cs) + [FsmTextHook.BuiltInTargets.cs](FsmTextHook.BuiltInTargets.cs) | FSM action fields, `FsmString` variables, `BuildString` parts, `SetProperty` `StringParameter`. Each target is `(objectPath, fsmName, stateName, actionIndex)` or `WholeFsm`. | OncePerScene |
| [ModTextTranslator.cs](ModTextTranslator.cs) | Installs Harmony patches for supported community mods. Patch registrations live for the session. It clears transient state on scene changes and binds the active dictionary during initialization. | Fast until resolved |
| [ExpandedAudioSubtitleSurface.cs](ExpandedAudioSubtitleSurface.cs) | Indexes audio sources and updates HUD and overhead captions. | PerFrame while active |
| [TextureReplacementSurface.cs](TextureReplacementSurface.cs) | Reads texture ZIPs, replaces eligible textures, tracks original assets and handles known dynamic screens. | OncePerScene or a short PerFrame delay |

[TextMeshTranslator.cs](TextMeshTranslator.cs) is a service shared by the surfaces and the main scene scan. It translates a TextMesh, maps its font and applies the layout rule. Scene changes clear its per-object state.

The early GAME pass covers the classifieds before the game composes its cover. Audio indexing waits for `Mod_PostLoad`, which starts the scheduler. F8 and enabling expanded subtitles also refresh audio sources in GAME.

### Hot reload (F8)

`ReloadTranslationsRoutine` in [MWC_Localization_Core.cs](MWC_Localization_Core.cs) stages edits before replacing live data.

1. Record the current level and scene. Read the candidate pack and fonts while the current scheduler and live dictionaries remain intact. Use `TranslationDiagnostics.Error(filePath, line, message)` for validation errors and `Warn` for recoverable conflicts. Line numbers are one-based. Use zero for a file-level problem. The first startup can use partial data and recover via F8. On F8, a validation error cancels the replacement and reports the first problem.
2. After validation, `ApplyPack` pauses scheduled work and calls `Reset()` and `ClearTranslations()` on each surface in that order. Clear utility caches, restore original text adjustments and call `translator.PrepareForReload()` to prune destroyed objects while retaining live source text and font state.
3. Keep the live `TranslationDictionary` and `LocalizationConfig` objects. Use `ReplaceWith` so injected actions keep valid references, refresh font mappings and initialize surfaces with prepared data. Keep this step synchronous. `FsmArrayTranslator` copies the prepared teletext into its existing dictionary to preserve injected references.
4. Scan TextMeshes once, in batches of 64, including inactive objects. Stop scene work if the scene changes. Run the applicable initial passes, layout adjustments and dynamic texture updates. Resume the scheduler when present.
5. When adding state to a surface, cover scene state in `Reset()` and owned translation data in `ClearTranslations()`. Stage any extra pack files alongside the existing ones so validation completes before the live data changes.

### Caching invariants

- `LocalizationUtils` caches up to 10,000 object paths and successful `GameObject.Find` results.
- `TextMeshTranslator` retains the source and last output for each translated mesh. A game write supersedes the previous source when the output differs. Reuse an unchanged translation only for the same path and dictionary revision. On F8, restore the source when a mapping disappears. Font ownership also tracks the original and applied atlas. Check the shared material before requesting a private instance.
- `TranslationDictionary` shares a 128-entry budget across global and scoped raw-source caches. Both positive and negative results are cached. Capacity clears leave `Revision` intact. Data changes invalidate cached translation results and advance the revision so injected actions reconsider their last source.
- `FsmTextHook` builds one temporary path index per pass, reuses proxy lists by root and clears translations between targets. Only resolved target keys are skipped in the next pass.
- **Scene change** uses `LocalizationUtils.PruneCaches()` to drop destroyed objects. Surface resets clear runtime state.
- **F8 reload** uses `LocalizationUtils.ClearCaches()` for path, object and missing-path caches. Keep live TextMesh originals and the type-level metadata caches in `FsmUtils`.
- If you add a new long-lived cache, wire it into the corresponding surface's `Reset()` or, for global utilities, into `ClearCaches`/`PruneCaches` in `LocalizationUtils`.
- `fontBundle` is intentionally `static` because MSCLoader can reconstruct the `Mod` instance during a session. Reopening the bundle leaks Unity assets.

### Static fonts in Unity 5

Keep `m_ConvertCase = -1` on the extended fonts. For uppercase-only faces such as `FugazOne-Regular`, point lowercase characters to the corresponding uppercase glyphs. With the game's original mode 1, Unity 5 skips accented letters even when their pixels and character records are present. Verify `Font.HasCharacter` and `Font.GetCharacterInfo` in the game and inspect `CRÉDITOS` and `NÃO IMPORTADO` after restarting. Keep the mixed-case `Dosis-SemiBold LowCase` mapping separate.

### Forced-font path prefixes

`LocalizationConfig.ForcedFontPathPrefixes` lists path roots that get the custom font applied even when the text isn't in the translation dictionary (teletext display, computer POS, unemployment letter, rally/service sheets, Yellow Pages, TV graphics). Check via `LocalizationConfig.IsForcedFontPath(path)`. New "show foreign font correctly even when text stays original" cases go here.

### Excluded paths

`TextMeshTranslator.ExcludedPath` is the explicit "do not touch" list — stereo bass LCD, VIN plate, custom-color picker buttons, FPS counter. Those have either dynamic numeric content or critical formatting.

## Conventions

- Translation lookups go through `TranslationDictionary` ([TranslationDictionary.cs](TranslationDictionary.cs)). Use `TryGetExact(source, path, out value)` for direct lookup with the bounded cache and `TryMatchPattern(source, path)` for pattern fallback. Always pass the current GameObject path so path-scoped entries (see below) resolve correctly. Pass `null` only when the caller truly has no path context. Don't reach into the underlying `Dictionary<string, string>` directly — normalization + caching happens inside.
- Entries registered via `TranslationDictionary.AddScoped(scopeId, pathPrefixes, entries)` are only visible to lookups whose `path` starts with one of `pathPrefixes` (ordinal `StartsWith`). This applies to `translate_magazine.txt`, which is restricted to `CARPARTS/PARTSYSTEM/PostSystem/` and `Sheets/YellowPagesMagazine/` (see `MagazineScopePathPrefixes` in [TranslationPack.cs](TranslationPack.cs)) so short tokens like `h.` don't leak into unrelated text. Scoped entries take priority over global entries.
- Add a translation surface by implementing `ITranslationSurface` and appending it to `surfaces` in `Mod_OnMenuLoad`. For mod-specific Harmony patches, follow `TryInstallSirkkaHook` in [ModTextTranslator.cs](ModTextTranslator.cs) and the [integration example](README.md#integrating-a-community-mod).
- New PlayMaker FSM hooks go in [FsmTextHook.BuiltInTargets.cs](FsmTextHook.BuiltInTargets.cs) via `AddTargetRule(...)`. Each rule lists a single source string. Rules with the same `(objectPath, fsmName, stateName, actionIndex)` are grouped automatically and sorted longest-source-first to handle overlapping matches.
- Use the `FsmUtils` reflection helpers in [FsmUtils.cs](FsmUtils.cs) (`GetFields`, `GetField`, `GetStringPartsField`). The type metadata cache avoids repeated reflection during scene scans.
- Use [CoreConsole.cs](CoreConsole.cs) for logging. The first `LocalizationConfig` summary precedes console initialization. The menu and game loading messages use `ModConsole.Print` directly. After initialization, `Print`, `Warning` and `Error` honor the toggles. `TranslationDiagnostics` logs validation details once. The F8 progress bar shows the first error regardless of the console settings.

## Output layout

The plugin goes in `Mods/MWC_Localization_Core.dll`. Place the [Brazilian Portuguese pack](dist/Assets/MWC_Localization_Core_BR/) under `Mods/Assets/MWC_Localization_Core_BR/`. `ModLoader.GetModAssetsFolder(this)` resolves that directory. The current [publish.config.json](publish.config.json) excludes the optional `texture/` folder from the release ZIP.
