# MWC Localization Core

A MSCLoader plugin system for My Winter Car that enables automatic localization without code modifications.

See at [NexusMods](https://www.nexusmods.com/mywintercar/mods/197)

> [!NOTE]
> If you are looking for a My Summer Car version of this plugin, please refer to [here](https://github.com/LucasMonFC/MWC_Localization_Core_BR/tree/MSC_Localization_Core_BR)

## Quick Start

### For Language Pack Creators

1. **Copy template files** from `dist/`
2. **Edit `l10n_assets/config.txt`** with your language settings
3. **Update translation files**:
   - `translate.txt` - Main UI text
   - `translate_msc.txt (optional)` - previous My Summer Car text
   - `translate_magazine.txt` - Classified Magazine keywords and price/phone format label
   - `translate_teletext.txt` - TV/Teletext content
   - `translate_mod.txt (optional)` - Mod content
   - `expanded_subtitles.txt (optional)` - Timed expanded audio subtitles
4. **(Optional)** Create custom fonts in `fonts.unity3d`
5. **(Optional)** Place ZIP texture packs in `texture/`
6. **Test in-game with F8 reload!**

### For Developers

Open `MWC_Localization_Core.sln` in Rider or Visual Studio and build in Release, or run `dotnet build MWC_Localization_Core.csproj -c Release`. See [Building the Plugin](#building-the-plugin) for requirements and install paths.

## Features

**Automatic Translation** - Scans TextMesh components and replaces text  
**Teletext/TV Translation** - TV news, weather, recipes get translated  
**Magazine Translations** - Special handling for Yellow Pages magazine  
**Configurable Fonts** - Map game fonts to localized custom fonts  
**Position Adjustments** - Fine-tune text placement per language  
**Live Reload** - Press F8 to test changes without restarting  
**Non-Latin Support** - Korean, Japanese, Chinese, Cyrillic, etc.  
**My Summer Car Compatibility** - Use previous MSC translation as basis

## File Structure

```
BepInEx/plugins/dist/
├── l10n_assets/
│   ├── config.txt                  # Language configuration
│   ├── translate.txt               # Main UI translations
│   ├── translate_magazine.txt      # Yellow Pages keywords and price/phone format label
│   ├── translate_teletext.txt      # TV/Teletext content translations
│   ├── translate_msc.txt           # Optional: My Summer Car compatibility
│   ├── translate_mod.txt           # Optional: Mod content translations
│   ├── expanded_subtitles.txt      # Optional: Timed expanded audio subtitles
│   └── fonts.unity3d               # Optional: Custom font asset bundle
└── MWC_Localization_Core.dll       # Core plugin module
```

## Configuration (config.txt)

### Basic Settings

```ini
# Your language information
LANGUAGE_NAME = Korean
LANGUAGE_CODE = ko-KR
```

| Setting | Purpose | Example |
|---------|---------|---------|
| `LANGUAGE_NAME` | Display name | `Korean`, `Español`, `日本語` |
| `LANGUAGE_CODE` | ISO language code | `ko-KR`, `es-ES`, `ja-JP` |

### Font Mappings

If you are using custom fonts, you must map original game fonts to them via `config.txt`:

```ini
[FONTS]
OriginalGameFont = YourCustomFont
FugazOne-Regular = MyFont-Bold
Heebo-Black = MyFont-Regular
```

Font assets must exist in `fonts.unity3d` with matching names (right side values).

### Texture Replacements

Place optional ZIP texture packs under `Mods/Assets/MWC_Localization_Core_BR/texture/`. Each PNG inside a ZIP replaces a loaded Unity texture when its file name matches the original texture name:

```text
Mods/Assets/MWC_Localization_Core_BR/texture/portuguese_textures.zip
```

The loader scans material texture slots such as `_MainTex`, `_EmissionMap`, `_BumpMap`, `_MetallicGlossMap`, `_OcclusionMap`, and `_SpecGlossMap`. It also re-applies matching PNGs when known PlayMaker-driven screens swap their textures after load, such as order/payment sheets. File names must match the original texture name. The menu-only `drivers_lincence.png` replacement is applied during MainMenu load instead of GAME load. You can disable texture replacement in the mod settings; the change takes effect after F8 or on the next scene.

## Translation Files

### translate.txt - Main UI Translations

Main translation file that covers My Winter Car lines.

```
# Comments use #
# Keys are auto-normalized: UPPERCASE, no spaces

BEER = 맥주
BUCKET = 양동이
MONDAY = 월요일
WITHDRAWAL = 출금

# Multiline support (Use \n)
Welcome to My Winter Car = 마이 윈터 카에\n오신 것을 환영합니다
```

### translate_magazine.txt - Classified Magazine Format

This file keeps legacy Yellow Pages keyword translations plus the phone-label syntax for the price line format. The entries are loaded into the shared translation dictionary; generalized ArrayList/HashTable/FSM paths apply them at runtime.

```
# Magazine abbreviations (comma-separated)
headlgh.l = 좌.전조등
headgskt. = 헤.가스켓
supp.arm = 서스.암

# Phone label for price lines
# Used in lines like "h.149,- puh.123456" -> "149 MK, ${PHONE} - (08)123456"
PHONE = 전화
```

The loader derives the FSM `BuildString` pieces from this entry:
- `h.` becomes empty
- `,- puh.` becomes ` MK, ${PHONE} - `

### translate_teletext.txt - TV/Teletext Content

Category-based translations for TV teletext (news, weather, recipes, etc.) & TV chat pages.
This separate file was introduced to workaround the game constantly trying to overwrite translations from plugin.

**ORDER & [CATEGORY] MATTERS!**
At least in this file. It's recommended NOT to modify these.

```
# Category sections match teletext pages
[day]
MONDAY = 월요일
TUESDAY = 화요일

[kotimaa]
# Domestic news headlines (in order they appear)
MAKELIN CEO FIRED = 마켈린 CEO 해고
TAXI REFORM PLANNED = 택시 개혁안

[urheilu]
# Sports news
FOOTBALL RESULTS = 축구 결과

# Multi-line format:
Long news
Headline here
=
긴 뉴스
헤드라인
```

**Categories:**
- `day` - Day names
- `kotimaa` - Domestic news
- `ulkomaat` - Foreign news  
- `talous` - Economy news
- `urheilu` - Sports news
- `ruoka` - Recipes
- `ajatus` - Quotes
- `kulttuuri` - Culture

Please note that few TV lines might not 'look translated' due to the reason mentioned above.

### translate_msc.txt - My Summer Car Compatibility (Optional)

You can reuse translation files from My Summer Car as a base. Many UI texts are shared between games.

Contents from `translate.txt` (MWC-specific) will override `translate_msc.txt` entries.

### expanded_subtitles.txt - Expanded Audio Subtitles (Optional)

This file stores transcript segments synchronized to a game's audio clip. Each record
uses the audio clip name and a timestamp in seconds. The duration can be `0` to keep
the segment visible until the next timestamp, or until the audio clip ends for the
last segment.

```text
# TYPE|name|timestamp|duration|localized text
CLIP|example_audio_clip|0|2.5|First translated segment
CLIP|example_audio_clip|2.5|0|Second translated segment
```

`CLIP` matches `AudioClip.name`; `OBJECT` matches the `AudioSource` GameObject name.
Text after the fourth `|` is kept as the subtitle text.

## Text Adjustments (Optional)

Fine-tune text placement, size, spacing, and width for better appearance without code changes.

### Configuration

```ini
[POSITION_ADJUSTMENTS]
Conditions = X,Y,Z[,FontSize,LineSpacing,WidthScale]
```

### Condition Syntax

| Condition | Matches When |
|-----------|--------------|
| `Contains(path)` | Path contains text |
| `EndsWith(path)` | Path ends with text |
| `StartsWith(path)` | Path starts with text |
| `Equals(path)` | Path exactly matches |
| `!Contains(path)` | Path does NOT contain (negation) |

**Tip:** Use the BepInEx console (F12) to see GameObject paths when text appears. This helps you write conditions.

### Examples

```ini
# Position adjustment only: Shift HUD labels down (Y = -0.05)
Contains(GUI/HUD/) & EndsWith(/HUDLabel) = 0,-0.05,0

# Make text wider: Scale width to 1.2x (last parameter)
Contains(Systems/Narrow/Text) = 0,0,0,,,1.2

# Full adjustment: position + size + line spacing + width
Contains(GUI/Menu/Title) = 0,0.1,0,0.12,1.0,1.3

# Skip parameters with commas: position + width scale (skip font size and line spacing)
Contains(PERAPORTTI/ATMs/) & EndsWith(/Text) = 0,0.25,0,,,0.9

# Combine multiple conditions with negation
Contains(PERAPORTTI/ATMs/) & !Contains(/Row) & EndsWith(/Text) = 0,0.25,0
```

### Parameter Format

```
X,Y,Z[,FontSize,LineSpacing,WidthScale]
```

| Parameter | Type | Purpose | Example Values |
|-----------|------|---------|----------------|
| **X** | Required | Horizontal offset (+ right, - left) | `0`, `0.5`, `-0.3` |
| **Y** | Required | Vertical offset (+ up, - down) | `0`, `0.25`, `-0.05` |
| **Z** | Required | Depth offset (rarely needed) | `0` |
| **FontSize** | Optional | Character size (TextMesh.characterSize) | `0.1`, `0.15`, `0.2` |
| **LineSpacing** | Optional | Line spacing multiplier | `1.0`, `1.2`, `0.8` |
| **WidthScale** | Optional | Character width scale (transform.localScale.x) | `1.0`, `1.2` (wider), `0.8` (narrower) |

**Tips:**
- Leave optional parameters empty to skip: `0,0,0,,1.2` (skip FontSize, set LineSpacing)
- Use `WidthScale > 1.0` to make text wider (good for narrow fonts)
- Use `WidthScale < 1.0` to make text narrower (good for condensed layouts)
- Combine with FontSize to control both height and width independently

### Testing position adjustments

The mod records each adjusted object's original position. For text it also saves the original font size, line spacing and scale. Press **F8** after editing a rule to restore those values and apply the new offsets once. If a sheet moves after you open it, include its object path and the steps to reproduce the movement in your issue.

## Creating Custom Fonts (Optional)

For languages requiring special font support (better readability, special characters, etc.):

1. **Prepare fonts** - TrueType (.ttf) or OpenType (.otf)
2. **Create Unity assets** - Use Unity 5.0.0f4 (same version as My Winter Car)
3. **Build AssetBundle** - Name it `fonts.unity3d`
4. **Match names** - Font asset names must match `config.txt` [FONTS] section values
5. **Place in l10n_assets** - Put `fonts.unity3d` alongside other translation files

**Unity Setup Notes:**
- Unity 5.0.0f4 has broken licensing - install 5.6.7f1 first to activate, then run 5.0.0f4
- AssetBundle build target must match game (typically Windows Standalone)

## Testing & Development

### Live Reload (F8 Key)

Press **F8** in-game to reload all configuration and translation files instantly:
- Edit `config.txt`, translation files, etc.
- No game restart needed
- Perfect for iterative translation work

### Debug Workflow

1. Enable BepInEx console: Edit `BepInEx/config/BepInEx.cfg`
   - Set `Enabled = true` under `[Logging.Console]`
2. Launch game and press **F12** to open console
3. Check for configuration errors and translation status
4. Watch for GameObject paths when text appears (helps with position adjustments)
5. Edit files and press **F8** to test changes
6. Repeat until perfect

### Common Issues

**Text not translating?**
- Enable console messages via MSCLoader Mod settings
- Check console (F12) for errors
- Make sure key matches
- For teletext, check if you're using the right category section

**Wrong font?**
- Verify font names in `config.txt` [FONTS] section
- Check if `fonts.unity3d` exists and loads successfully
- Console will show "Loaded [font] for [original]" messages

**Text position off?**
- Use `Developer Toolkit` or something else to find GameObject path
- Add position adjustment in `config.txt`
- Test with F8 reload

### Building the Plugin

Install My Winter Car with MSCLoader and use .NET SDK 9 or later on Linux or Windows. Visual Studio 2022 17.12 or later also works on Windows. The first build restores the .NET Framework 3.5 reference assemblies from NuGet.

Close the game and build the solution in Rider or Visual Studio. MSBuild copies the DLL to `dist/` and the game's existing `Mods/` folder. Debug also installs the PDB. If the installed DLL differs, the previous version is saved under `~/.local/state/mwc-build/backups/` on Linux or `%LOCALAPPDATA%/mwc-build/backups/` on Windows. Existing translations and textures stay in place.

For nonstandard Steam libraries, set `MWC_GAME_DIR` to the game's `mywintercar_Data/Managed` directory before opening the IDE. Set `MWC_MODS_DIR` if your loader uses another Mods folder. The optional PowerShell wrapper also searches Steam's library list.

```sh
dotnet build MWC_Localization_Core.csproj -c Release
dotnet build MWC_Localization_Core.csproj -c Release -p:InstallMod=false
```

The second command updates only the build output and `dist/`. The equivalent PowerShell commands work in PowerShell 7 on Linux and Windows or Windows PowerShell 5.1.

```powershell
./build.ps1
./build.ps1 -NoInstall
./build.ps1 -Configuration Debug
```

### Publishing the Brazilian Portuguese pack

`publish.ps1` builds Release with `-NoInstall`, leaves the game folder untouched and packages the DLL together with `Assets/MWC_Localization_Core_BR` for the [Brazilian Portuguese NexusMods page](https://www.nexusmods.com/mywintercar/mods/213). The `texture` subfolder is excluded from the ZIP. It uploads a new version of the existing active file; the first file must already be on the page.

For a local packaging check that does not contact NexusMods:

```powershell
./publish.ps1 -PackageOnly
```

The zip is written to the ignored `publish/` folder. To publish, create a [NexusMods API key](https://www.nexusmods.com/settings/api-keys), copy `.env.example` to `.env`, and fill in `NEXUSMODS_API_KEY`. The `.env` file is ignored by Git. Add a section for the release version from `MWC_Localization_Core.cs` to `CHANGELOG.md`, then review the target and package with:

```powershell
./publish.ps1 -DryRun
```

When the preview is correct, run `./publish.ps1`; the script asks for confirmation before uploading. `publish.config.json` controls the mod ID, package contents and output zip name. `-SkipBuild`, `-Only <key>`, `-Force`, and `-ArchivePreviousVersion` are available for maintainer recovery and release options; see `Get-Help ./publish.ps1 -Full`.
