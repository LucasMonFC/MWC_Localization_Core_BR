# AGENTS.md

This file provides guidance to AI agents when working with code in this repository.

## Project

MSCLoader mod for **My Summer Car** (Unity 5.x + PlayMaker FSM). It acts as a localization framework for the MSC port: language packs ship `.txt` files and optional `fonts.unity3d` under the MSCLoader asset folder for the mod ID. This branch uses the mod ID `MSC_Localization_Core_BR` and reads assets from `Mods/Assets/MSC_Localization_Core_BR/`.

End-user docs for translation file formats, position adjustment syntax, and the F8 reload workflow live in [README.md](README.md). This file covers runtime architecture and maintenance notes.

## Build

```sh
dotnet build MSC_Localization_Core.csproj -c Release
dotnet build MSC_Localization_Core.csproj -c Debug -p:InstallMod=false
```

- Use .NET SDK 9+ on Linux or Windows, or Visual Studio 2022 17.12+ on Windows. NuGet restores the .NET Framework 3.5 reference assemblies. C# 13 syntax is supported, but BCL APIs must work with Unity Full v3.5.
- [Directory.Build.props](Directory.Build.props) resolves `GameDir` from the command line, `MSC_GAME_DIR`, or Steam paths. It must point to `mysummercar_Data/Managed` with the game and MSCLoader DLLs. The optional [build.ps1](build.ps1) also searches `libraryfolders.vdf` and App ID 516750.
- [MSC_Localization_Core.csproj](MSC_Localization_Core.csproj) stages the DLL in `dist/` after Build. Unless `InstallMod=false` or `MSCMODSFOLDER=NONE`, it backs up changed DLLs and installs into `MSCMODSFOLDER` (defaults to the game's Mods folder, override with `MSC_MODS_DIR`). Debug installs the PDB and runs a present `debug.bat` on Windows.
- PowerShell 7 or Windows PowerShell 5.1 can run `./build.ps1 -NoInstall` or `./publish.ps1 -PackageOnly`. Packaging builds Release without installing. Use `-PackageOnly` for local checks without contacting NexusMods.

## Runtime Architecture

### MSCLoader lifecycle wiring

[MSC_Localization_Core.cs](MSC_Localization_Core.cs) registers callbacks in `ModSetup()`; that method should stay logic-free. Real work happens in:

| Callback | When | Responsibility |
|---|---|---|
| `Mod_Settings` | once, settings UI build | F8 reload keybind, debug-log toggles |
| `Mod_OnMenuLoad` | each MainMenu enter | Load config + fonts + main translation files, build surfaces, run initial passes for MainMenu |
| `Mod_PostLoad` | once after GAME loads | Translate scene, run initial passes for GAME, spawn the `MSC_LateUpdateHandler` GameObject |
| `Mod_Update` | every frame | F8 hotkey, scene-change detection, cache pruning, LateUpdateHandler teardown |

`LateUpdate` and `FixedUpdate` declared on a `Mod` subclass do not auto-run. Continuous per-frame work is delegated to [LateUpdateHandler.cs](LateUpdateHandler.cs), a `MonoBehaviour` hosted on a created GameObject `MSC_LateUpdateHandler`.

### Why LateUpdate Matters

The game rebuilds TextMesh content, FSM string values, and ArrayList contents during its own `Update()`. Patching during MSCLoader's `Update` callback can be overwritten the same frame. `LateUpdateHandler.LateUpdate` runs after all `Update` calls, so monitor/translate work there is stable.

### Surface Abstraction

Every place the mod patches text is modeled as an `ITranslationSurface` ([TranslationSurface.cs](TranslationSurface.cs)). The main class holds a single `List<ITranslationSurface>` and dispatches lifecycle calls uniformly:

```csharp
ctx = new TranslationContext(translations, customFonts, config, translator, assetsFolder);
foreach (s in surfaces) s.Initialize(ctx);
foreach (s in surfaces) s.InitialPass();
foreach (s in surfaces) s.Reset();
foreach (s in surfaces) s.ClearTranslations();
```

Current surfaces:

| Surface | What it patches | Cadence |
|---|---|---|
| [FsmGuiTranslator.cs](FsmGuiTranslator.cs) | Built-in GUI indicator TextMeshes by injecting translation actions after PlayMaker `SetProperty` writes; also keeps `Partname` layout aligned with multiline subtitles | Slow until injected |
| [FsmArrayTranslator.cs](FsmArrayTranslator.cs) | `Systems/Teletext/VKTekstiTV/Database` ArrayList content through category/index lookup, temporarily activating teletext when needed | Slow until complete |
| [ArrayListProxyHandler.cs](ArrayListProxyHandler.cs) | Hardcoded ArrayList paths such as HUD day names, plus known parent font paths | Slow |
| [FsmTextHook.cs](FsmTextHook.cs) + [FsmTextHook.BuiltInTargets.cs](FsmTextHook.BuiltInTargets.cs) | FSM action fields, `FsmString` variables, `BuildString` parts, `SetStringValue`, `SetProperty` string parameters, runtime teletext/weather/rally text, and rally result sheet sources | OncePerScene |
| [ModTextTranslator.cs](ModTextTranslator.cs) | Finds supported assemblies, attaches UI translators and installs the GoKart sign and artwork hooks | Slow until complete |
| [TextureReplacementSurface.cs](TextureReplacementSurface.cs) | Replaces matching textures, including shared title names resolved by dimensions | OncePerScene or a short delay for optional mod textures |
| [ExpandedAudioSubtitleSurface.cs](ExpandedAudioSubtitleSurface.cs) | Reads `expanded_subtitles.txt` and synchronizes the primary and shadow subtitle meshes with matching audio playback | PerFrame while enabled with eligible audio sources |

The early GAME pass defers audio indexing to `Mod_PostLoad`. F8 and enabling expanded subtitles in GAME also rebuild the audio source index. Dialogue takes priority over dynamic radio and TV sources.

`LateUpdateHandler.Initialize` offsets consecutive `Slow` surfaces by `ARRAY_MONITOR_STEP_INTERVAL` so they do not all fire on the same frame. Completed surfaces retire. A pending HUD layout request can wake the scheduler for one frame.

## Translation Pipeline

1. **Config** ([LocalizationConfig.cs](LocalizationConfig.cs)) parses `config.txt`: language metadata, `[FONTS]` mapping, and `[POSITION_ADJUSTMENTS]`. Forced-font path prefixes and polling constants live in code.
2. **Main translation files** load in this order, with later files overriding earlier files:
   - `translate.txt`
   - `translate_mod.txt`
3. **Teletext** loads `translate_teletext.txt` in [FsmArrayTranslator.cs](FsmArrayTranslator.cs). It translates MSC teletext database arrays by temporarily activating `Systems/Teletext` when needed, preserving category lookup and index fallback. TV chat sections are intentionally not supported for MSC.
4. **FSM/runtime translations** use the same shared dictionary. `FsmTextHook` handles direct FSM action/string assignments and runtime teletext strings such as page 188 weather and page 250 rally day labels.
5. **Pattern translations** are detected from entries with `{0}`/`{1}` placeholders and stored in `TranslationDictionary`; single-slot patterns also derive static piece entries for FSMs that build strings in parts.

All key/value files are normalized by `LocalizationUtils.FormatUpperKey` at insertion into `TranslationDictionary`. Use `\=` for literal equals signs and `\n` for newlines in values.

## Hot Reload

`ReloadTranslationsRoutine()` in [MSC_Localization_Core.cs](MSC_Localization_Core.cs) handles the full reload.

1. Stop scheduled work, clear the dictionary and patterns, then call `Reset()` and `ClearTranslations()` in that order on each surface.
2. Clear scene and translation caches and restore the original text adjustments.
3. Reload config, fonts, `translate.txt` and `translate_mod.txt`.
4. Reinitialize the surfaces, including the teletext dictionary.
5. Translate and reapply fonts in one scene scan. Run the current scene’s initial passes if that scene is still loaded.
6. Restart the `LateUpdateHandler` scheduler if present.

When adding new state to a surface, wire it into `Reset()` for runtime caches and `ClearTranslations()` for owned translation data.

## Caching Invariants

- `LocalizationUtils` caches up to 10,000 object paths and successful `GameObject.Find` lookups.
- `TextMeshTranslator` caches the font atlas per renderer. Check the shared material before requesting a private instance.
- `TranslationDictionary` keeps a bounded recent raw-source lookup cache.
- `FsmGuiTranslator` caches injected GUI FSM targets and the shared `Partname` layout helper.
- `FsmTextHook` builds one temporary path index per pass, reuses proxy lists by root and clears translations between targets. The next pass skips resolved target keys.
- Scene changes use `LocalizationUtils.PruneCaches()`; F8 reload uses `LocalizationUtils.ClearCaches()`.
- `fontBundle` is intentionally static because MSCLoader can reconstruct the `Mod` instance during a session.

## Porting Notes

- `translate_msc.txt` and `translate_magazine.txt` are not loaded in the MSC port.
- Magazine, MWC VIN plate, TV chat, ATM, Fleetari payment, and PostSystem keyword hash-table logic have been removed.
- Rally result sheets remain supported through FSM hooks and forced-font paths.
- Long dialogue belongs in `expanded_subtitles.txt`. Use the actual MSC clip names and playback positions. Keep short translations in `translate.txt` for the regular HUD. Do not change source FSM waits or add manual duration fallbacks.
- New PlayMaker FSM hooks belong in [FsmTextHook.BuiltInTargets.cs](FsmTextHook.BuiltInTargets.cs) via `AddTargetRule(...)`.
- Console output should go through `CoreConsole.Print/Warning/Error`, not `ModConsole` directly.

## Output Layout

The shipping mod is `MSC_Localization_Core.dll` plus the contents of [dist/Assets/MSC_Localization_Core_BR/](dist/Assets/MSC_Localization_Core_BR/). At runtime the mod expects those assets under `Mods/Assets/MSC_Localization_Core_BR/`.
