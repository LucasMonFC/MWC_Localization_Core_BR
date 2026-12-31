# MSC Localization Core

MSCLoader localization framework for **My Summer Car**. 

The bundled language pack ships the `.txt` files and optional `fonts.unity3d` under `Mods/Assets/MSC_Localization_Core_BR/`, matching the current mod ID; this DLL loads them and applies translations to TextMesh, PlayMaker FSM strings, teletext arrays, HUD text, rally sheets, computer screens, and selected ArrayList-backed game data.

## Quick Start

### For Language Pack Creators

1. Copy the template files from `dist/`.
2. Edit `dist/Assets/MSC_Localization_Core_BR/config.txt` with your language settings.
3. Update translation files:
   - `translate.txt` - main game/UI/FSM text, including the former MSC-specific entries.
   - `expanded_subtitles.txt` - optional subtitles synchronized to spoken audio.
   - `translate_teletext.txt` - teletext database text.
   - `translate_mod.txt` - optional mod text.
4. Optionally create custom fonts in `fonts.unity3d`.
5. Test in-game with F8 reload.

### For Developers

Open `MSC_Localization_Core.sln` in Rider or Visual Studio and build in Release, or run `dotnet build MSC_Localization_Core.csproj -c Release`. See [Build](#build) for requirements and install paths.

## Features

**Automatic Translation** - Scans TextMesh components and replaces text.
**FSM GUI Translation** - Injects lightweight PlayMaker actions for vanilla GUI indicators instead of polling those TextMeshes every frame.
**PlayMaker FSM Hooks** - Patches known FSM action fields and variables used by menus, sheets, rally UI, computer screens, and teletext.
**Teletext Translation** - Translates `VKTekstiTV` database pages through `translate_teletext.txt`, plus runtime weather and rally-day strings on teletext pages that the game rebuilds while the TV is open.
**Expanded audio subtitles** - Displays dialogue in short segments timed to the playing clip. The option is on by default and can be changed in the mod settings during play.
**Configurable Fonts** - Maps original game fonts to localized custom fonts.
**Non-ASCII Support** - Custom fonts and forced-font paths keep accented text and other non-ASCII glyphs readable on surfaces that the game rebuilds dynamically.
**PNG Texture Replacements** - Replaces loaded material textures with PNG files inside language-pack ZIPs by matching the original Unity texture name.
**Position Adjustments** - Fine-tunes text placement per language.
**Live Reload** - Press F8 to reload config, translations, and runtime caches without restarting the game.

## File Structure

```text
dist/
|-- Assets/
|   `-- MSC_Localization_Core_BR/
|       |-- config.txt
|       |-- translate.txt
|       |-- expanded_subtitles.txt
|       |-- translate_teletext.txt
|       |-- translate_mod.txt
|       |-- fonts.unity3d
|       `-- texture/
|           `-- *.zip
`-- MSC_Localization_Core.dll
```

At runtime, MSCLoader resolves the assets folder from the mod ID. With the current mod ID, place the assets under:

```text
Mods/Assets/MSC_Localization_Core_BR/
```

## Configuration

### Basic Settings

```ini
LANGUAGE_NAME = Brazilian Portuguese
LANGUAGE_CODE = pt-BR
```

| Setting | Purpose | Example |
|---------|---------|---------|
| `LANGUAGE_NAME` | Display name | `Brazilian Portuguese` |
| `LANGUAGE_CODE` | ISO language code | `pt-BR` |

### Font Mappings

If you use custom fonts, map original game font names to AssetBundle font names:

```ini
[FONTS]
FugazOne-Regular = MyLocalizedFont
Heebo-Black = MyLocalizedFont-Bold
```

Each name on the right must exist in `fonts.unity3d`. The Brazilian Portuguese pack maps both MSC Dosis fonts to `Dosis-SemiBold LowCase` to preserve their original mixed-case glyphs. F8 reloads the mappings. Restart the game after replacing the bundle itself.

### PNG Texture Replacements

Place ZIP texture packs under `Mods/Assets/MSC_Localization_Core_BR/texture/`. Each PNG inside the ZIP must match the original Unity texture object name, without extension:

```text
Mods/Assets/MSC_Localization_Core_BR/texture/portuguese_textures.zip
```

Wild Vest and Fishgame both use a texture named `title`. Keep their original dimensions (320 × 240 for Wild Vest and 255 × 50 for Fishgame). A pack can include both `title.png` and a numbered export such as `title #123.png`. The loader uses the dimensions to select the matching image and ignores the export number.

The loader scans material texture slots such as `_MainTex`, `_BumpMap`, `_EmissionMap`, and related Unity shader properties. It also handles UI sprites and `ScreenOverlay` textures such as camera helmet overlays. It runs on GAME scene load and again on F8 reload. The menu-only `drivers_lincence.png` replacement is applied during MainMenu load instead. You can disable texture replacement in the mod settings; the change takes effect after F8 or on the next scene.

## Translation Files

### translate.txt

Main translation file for UI, TextMesh scans, FSM hook source strings, HUD text, computer text, rally sheets, and dynamic strings handled by the shared translation dictionary.

```ini
# Comments use # or //
# Keys are normalized internally: uppercase and whitespace-stripped

MONDAY = SEGUNDA-FEIRA
CONNECTION CLOSED = CONEXÃO FECHADA
WELCOME TO YOUR NEW LIFE = BEM-VINDO À SUA NOVA VIDA

# Multiline support
RALLY RESULTS = RESULTADOS DO RALLY
```

Use `\=` when a source or translation contains a literal equals sign, and `\n` for new lines.

For dynamic text, number the source placeholders in order from `{0}` up to `{19}`. Put literal text between consecutive placeholders. The translation can reorder, repeat or omit source parameters. A single-slot pattern can also supply fragments to PlayMaker `BuildString` actions. Exact translations remain independent of these fragments.

```ini
Overspeeding. {0}km/h at {1}km/h vehicle limit. = Excesso de velocidade. {0} km/h em zona de {1} km/h.
```
`translate_msc.txt` is no longer loaded in the MSC port; keep those entries in `translate.txt`. `translate_magazine.txt` is also not loaded because MSC does not have the MWC magazine surface.

### expanded_subtitles.txt

Expanded HUD subtitles for 3D audio appear within 7 meters, or closer if the source has a shorter range. Walking away hides the caption. Coming back during playback shows the current line. Non-spatial audio has no distance limit.

For a source that changes clips during play, add `DYNAMIC|full GameObject path`. The source uses the matching `CLIP` entry for the audio currently playing. Dialogue takes priority over these sources in the HUD.

Use one UTF-8 line per segment in the form `CLIP|clip name|start|duration|text`. Use the in-game AudioClip name without a file extension. Both time fields are in seconds with a decimal point. A duration of `0` keeps the line visible until the next segment or the end of playback.

```text
CLIP|cal_lift|0.00|0|Alô? Escuta...
CLIP|cal_lift|2.55|0|Já liguei pra todo mundo.
CLIP|cal_lift|6.80|0|Ninguém atende, porra!
```

Use `OBJECT` in place of `CLIP` to match the name of the GameObject with the AudioSource. When names repeat, use the complete hierarchy path, such as `OBJECT|MasterAudio/Teimo/keskari2|0.00|0|Belo dedo!`, to target a specific speaker. For a label above a nearby speaker, add a separate `OVERHEAD|CLIP|clip name` or `OVERHEAD|OBJECT|object name` line. Overhead labels are visible within 7 meters.

Press **F8** to reload edits. The subtitles follow the current playback position without changing the game's dialogue timers. Regular translations in `translate.txt` remain available when expanded subtitles are disabled or the file is missing.

### translate_teletext.txt
Keep the `[category]` headers and original entry order when editing the teletext database. The game rebuilds some pages while the TV is open. MSC matches the original lines after trimming whitespace on each line. Each source should have a single translation across categories. MSC does not use TV chat sections.

```ini
[day]
MAANANTAI = SEGUNDA
TIISTAI = TERÇA

[kotimaa]
Original headline
=
Manchete traduzida
```

For multiline teletext entries, keep the `=` separator on its own line. The translated block can use more lines than the original, but should still be written to fit the TV page width and the normal teletext body area.

Current MSC teletext sections:

| Section     | Content       |
|-------------|---------------|
| `day`       | Day names     |
| `kotimaa`   | Domestic news |
| `ulkomaat`  | Foreign news  |
| `talous`    | Economy news  |
| `urheilu`   | Sports news   |
| `ruoka`     | Recipes       |
| `ajatus`    | Quotes        |
| `kulttuuri` | Culture       |

Some short dynamic strings on teletext pages, such as page 188 weather conditions and page 250 rally day labels, are handled through `FsmTextHook` rules while still using translations from the shared dictionary.

### translate_mod.txt

Use the same `key = value` format as `translate.txt` for optional mod translations. The main file takes priority when a normalized key or identical source pattern appears in both files. Within a file, the last duplicate wins. Patterns with more literal text are tried first within each file. Keep general patterns above specific ones to avoid overlap warnings.

## Removed MWC Surfaces

The MSC port does not load or maintain the old MWC-only magazine, VIN plate, ATM/payment, Fleetari payment breakdown, TV chat, or PostSystem keyword hash-table translation paths.

## Text Adjustments

Use `[POSITION_ADJUSTMENTS]` in `config.txt` to fine-tune position, font size, line spacing, and width scale for matched TextMesh paths. Rules are matched against full GameObject paths.

### Configuration

```ini
[POSITION_ADJUSTMENTS]
Contains(GUI/HUD/) & EndsWith(/HUDLabel) = 0,-0.05,0
Contains(Sheets/RallyResults) = 0,0,0,0.08,0.9,1.1
```

### Condition Syntax

Combine multiple conditions with `&`. Prefix a condition with `!` to negate it.

| Condition                | Matches When                                                       |
|--------------------------|--------------------------------------------------------------------|
| `Contains(path)`         | Path contains text                                                 |
| `EndsWith(path)`         | Path ends with text                                                |
| `StartsWith(path)`       | Path starts with text                                              |
| `Equals(path)`           | Path exactly matches                                               |
| `GameObjectEquals(path)` | Applies the offset to the matched GameObject instead of a TextMesh |
| `!Contains(path)`        | Path does not contain text                                         |

Use the MSCLoader console/debug options or an object inspection tool to find GameObject paths while tuning rules.

### Examples

```ini
# Position adjustment only: shift HUD labels down
Contains(GUI/HUD/) & EndsWith(/HUDLabel) = 0,-0.05,0

# Make text wider: scale width to 1.2x
Contains(YARD/Building/BEDROOM1/COMPUTER/SYSTEM/POS) = 0,0,0,,,1.2

# Full adjustment: position + size + line spacing + width
Contains(Sheets/RallyResults) = 0,0,0,0.08,0.9,1.1

# Skip font size and line spacing, only changing width
Contains(Systems/Teletext/) & EndsWith(/Text) = 0,0,0,,,0.95

# Move a whole GameObject once
GameObjectEquals(Sheets/RallyResults) = 0,0.05,0

# Combine multiple conditions with negation
Contains(GUI/Indicators/) & !Contains(/Shadow) = 0,0,0,0.12
```

### Parameter Format

Use a period for decimals on every system. Commas separate fields. Leave optional fields empty to keep their original values.

```text
Conditions = X,Y,Z[,FontSize,LineSpacing,WidthScale]
```

| Parameter     | Type     | Purpose                  | Example Values       |
|---------------|----------|--------------------------|----------------------|
| `X`           | Required | Horizontal offset        | `0`, `0.5`, `-0.3`   |
| `Y`           | Required | Vertical offset          | `0`, `0.25`, `-0.05` |
| `Z`           | Required | Depth offset             | `0`                  |
| `FontSize`    | Optional | `TextMesh.characterSize` | `0.1`, `0.15`, `0.2` |
| `LineSpacing` | Optional | `TextMesh.lineSpacing`   | `1.0`, `1.2`, `0.8`  |
| `WidthScale`  | Optional | `transform.localScale.x` | `1.0`, `1.2`, `0.8`  |

Leave optional parameters empty to skip them, for example `0,0,0,,1.2`.

Tips:

- Use `WidthScale > 1.0` to make text wider.
- Use `WidthScale < 1.0` to make text narrower.
- Combine `FontSize` and `WidthScale` when a translated string fits vertically but not horizontally.
- `GameObjectEquals` only uses the `X,Y,Z` offset; font size, line spacing, and width scale are TextMesh-specific.

## Creating Custom Fonts

For languages requiring accented glyphs, Cyrillic, Japanese, Korean, Chinese, or other custom character coverage:

1. Prepare TrueType (`.ttf`) or OpenType (`.otf`) fonts.
2. Create Unity font assets with a Unity 5.x editor compatible with the game.
3. Build an AssetBundle named `fonts.unity3d`.
4. Make sure each font asset name matches the right side of the `[FONTS]` mapping in `config.txt`.
5. Place `fonts.unity3d` alongside the translation files in `Mods/Assets/MSC_Localization_Core_BR/`.

The bundle build target should match the game platform, normally Windows Standalone.

## Testing & Development

### Live Reload

Press **F8** in-game to validate and reload translations, font mappings and layout rules. The mod checks the configuration, translation files, teletext, enabled subtitles and mapped fonts before changing the active pack. If validation fails, the current translations stay active. The progress bar shows the first error and its line number when available.

- Edit `config.txt`, `expanded_subtitles.txt`, `translate.txt`, `translate_teletext.txt`, or `translate_mod.txt`.
- Return to the game and press F8.
- To restore a label or font, remove its entry or mapping and reload. Keep previously loaded files in place. A missing file cancels the reload.
- Enable warning and debug messages in the mod settings to see file diagnostics and load counts in the console.

For code changes, close the game, rebuild the mod and restart the game. MSBuild copies the DLL automatically. F8 reloads data and configuration.

### Debug Workflow

1. Enable debug and warning messages in the mod settings.
2. Launch the game and reproduce the text surface you are tuning.
3. Check MSCLoader console output or `output_log.txt` for configuration errors and translation status.
4. Use the object path shown by debug tooling, or inspect the scene with a developer/object toolkit, when writing `[POSITION_ADJUSTMENTS]`.
5. Edit files and press **F8** to test changes without restarting.

### Common Issues

**Text not translating?**

- Make sure the source text exists in the correct file.
- Use `translate.txt` for normal TextMesh/FSM/HUD/computer/sheet text.
- Use `translate_teletext.txt` only for teletext database categories.
- Check that escaped equals signs use `\=` and multiline values use `\n`.
- For dynamic text with numbers or names, prefer a `{0}`/`{1}` pattern entry in `translate.txt`.
- For dynamic FSM text, add or update an `AddTargetRule(...)` entry in `FsmTextHook.BuiltInTargets.cs`.

**Wrong font or missing accents?**

- Verify the original font name on the left side of `[FONTS]`.
- Verify the AssetBundle font asset name on the right side of `[FONTS]`.
- Make sure `fonts.unity3d` exists in the mod asset folder.
- Enable debug logs and check the console for `Fonte carregada` messages.

**Text position off?**

- Find the full GameObject path.
- Add or refine a `[POSITION_ADJUSTMENTS]` rule.
- Use F8 reload to test small changes quickly.

**Teletext still shows original short words?**

- Database articles belong in `translate_teletext.txt`.
- Runtime strings rebuilt by FSMs, such as weather conditions and rally day labels, need entries in `translate.txt` plus matching FSM target rules.

## Build

Install My Summer Car with MSCLoader and use .NET SDK 9 or later on Linux or Windows. Visual Studio 2022 17.12 or later also works on Windows. NuGet restores the .NET Framework 3.5 reference assemblies on the first build.

Close the game and build the solution in Rider or Visual Studio. MSBuild copies the DLL to `dist/` and the game's existing `Mods/` folder. Debug also installs the PDB. When replacing a different DLL, MSBuild saves the previous version in `~/.local/state/msc-build/backups/` on Linux or `%LOCALAPPDATA%/msc-build/backups/` on Windows. Existing translations and textures stay in place.

For nonstandard Steam libraries, set `MSC_GAME_DIR` to the game's `mysummercar_Data/Managed` directory before opening the IDE. Set `MSC_MODS_DIR` if your loader uses another Mods folder. The optional PowerShell wrapper also searches Steam's library list.

```sh
dotnet build MSC_Localization_Core.csproj -c Release
dotnet build MSC_Localization_Core.csproj -c Release -p:InstallMod=false
```

The second command updates only the build output and `dist/`. The PowerShell scripts work in PowerShell 7 on Linux and Windows or Windows PowerShell 5.1.

```powershell
./build.ps1
./build.ps1 -NoInstall
./build.ps1 -Configuration Debug
```

## Publishing to NexusMods

`publish.ps1` builds Release with `-NoInstall`, leaves the game folder untouched and packages the DLL with `Assets/MSC_Localization_Core_BR` for the [MSC PT-BR NexusMods page](https://www.nexusmods.com/mysummercar/mods/3939). Texture archives under the `texture` subfolder are excluded because they are published separately.

Create a local ZIP without contacting NexusMods:

```powershell
./publish.ps1 -PackageOnly
```

The ZIP is written to the ignored `publish/` folder. To publish, create a [NexusMods API key](https://www.nexusmods.com/settings/api-keys), copy `.env.example` to `.env`, and set `NEXUSMODS_API_KEY`. Never commit `.env`. Add a `## <version>` section to `CHANGELOG.md` matching `MSC_Localization_Core.cs`, preview with `./publish.ps1 -DryRun`, then run `./publish.ps1` and type `yes` to confirm.

`publish.config.json` selects the mod page and the existing NexusMods file to update. The first release file must already exist on the page. `-SkipBuild`, `-Only <key>`, `-Force`, and `-ArchivePreviousVersion` are available for maintainer use; run `Get-Help ./publish.ps1 -Full` for details.
