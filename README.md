# MWC Localization Core

A MSCLoader plugin system for My Winter Car that enables automatic localization without code modifications.

See at [NexusMods](https://www.nexusmods.com/mywintercar/mods/197)

> [!NOTE]
> If you are looking for a My Summer Car version of this plugin, please refer to [here](https://github.com/potatosalad775/MWC_Localization_Core/tree/msc)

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
4. **(Optional)** Create custom fonts in `fonts.unity3d`
5. **Test in-game with F8 reload!**

### For Developers

```powershell
.\build.ps1                     # Release (default)
.\build.ps1 -Configuration Debug
```

See the wiki: [Setting up development environment](https://github.com/potatosalad775/MWC_Localization_Core/wiki/Setting-up-development-environment).

## Features

**Automatic Translation** - Scans TextMesh components and replaces text  
**Teletext/TV Translation** - TV news, weather, recipes get translated  
**Magazine Translations** - Special handling for Yellow Pages magazine  
**Configurable Fonts** - Map game fonts to localized custom fonts  
**Position Adjustments** - Fine-tune text placement per language  
**Texture Replacement** - Swap in-game textures (signs, cards, overlays) with localized PNGs  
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
│   ├── fonts.unity3d               # Optional: Custom font asset bundle
│   └── texture/
│       └── *.zip                   # Optional: Replacement texture PNGs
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

### Drift-tracked paths

A few sheets (e.g. `Sheets/Magazine/Products`) can have their transform rewritten by the game while the screen is open, which would normally let the position offset drift. These paths are listed in a small in-code whitelist (`TextAdjustment.DriftTrackedPathPatterns`). Once a matching TextMesh is adjusted by the normal translation pass, only that touched TextMesh is re-pinned during LateUpdate. Adding a path to the whitelist is a code change, not a config change — open an issue if you find another sheet that flickers.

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

## Texture Replacement (Optional)

Some text in the game is baked into textures (driver's licence, rally registration card, signs, screen overlays). You can replace these with localized images:

1. **Name each PNG after the game texture** it replaces, e.g. `drivers_lincence.png` (the name must match the game's texture name exactly, including its typos; case-insensitive).
2. **Zip them** and put the `.zip` in the `texture/` subfolder of the assets folder. Every `.zip` there is scanned; folders inside the ZIP are fine, only the file name matters.
3. **Press F8** or reload the scene. The console logs each replacement, plus every PNG that didn't match any loaded texture.

Matching is global: every material (and camera `ScreenOverlay`) in the scene using a texture with that name gets the replacement. The original texture's wrap/filter settings are copied over.

Special cases:
- `drivers_lincence` is only applied in the Main Menu; every other texture is only applied in-game.
- **Rally registration card**: the card's textures are swapped at runtime, so renderers under `RallyRegistration` look up `<texture name>card` instead (e.g. `rally_registercard.png`). `rally_registercard` is also applied to any material named `cover 1`.

Players can turn this off with **Enable texture replacement** in the mod settings. The change takes effect on F8 or the next scene load; F8 restores the original textures.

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

```powershell
.\build.ps1                     # Release (default)
.\build.ps1 -Configuration Debug
```

`dotnet build` is **not** supported — the project is a legacy .NET Framework 3.5 csproj. `build.ps1` uses Visual Studio 2022's `MSBuild.exe` and auto-detects your My Winter Car install via the Steam registry + `libraryfolders.vdf`. Full details: [Setting up development environment](https://github.com/potatosalad775/MWC_Localization_Core/wiki/Setting-up-development-environment).

### Publishing to NexusMods (Maintainers)

`publish.ps1` builds the plugin, zips it, and uploads the zip(s) to a NexusMods mod page as new versions of files that already exist there. It runs locally because the build needs the game's DLLs. Which mod and which files it publishes is set in [publish.config.json](publish.config.json).

**Configuring for your own mod page**

The config in this repository publishes the two files of the [core mod page](https://www.nexusmods.com/mywintercar/mods/197). If you maintain a language pack on your own page, replace it with your own. A single zip holding the DLL and your translations needs only this:

```json
{
  "modId": "1234",
  "packages": [
    {
      "zipName": "MyLanguagePack-{version}.zip",
      "content": ["MWC_Localization_Core.dll", "Assets/MWC_Localization_Core"]
    }
  ]
}
```

| Setting | Meaning |
|---|---|
| `modId` | The number in your mod page URL (`nexusmods.com/mywintercar/mods/<modId>`) |
| `gameDomain` | The game part of that URL. Default `mywintercar` |
| `archivePreviousVersion` | `true` moves the previous version of each file to the archive. Default `false` |
| `changelogFile` | Markdown changelog to read, relative to the config file. Optional |
| `packages` | One entry per file on your mod page; each becomes one zip |
| `packages[].content` | Files and folders to zip, relative to `dist/`. They keep the same relative paths inside the zip |
| `packages[].zipName` | Name of the zip, written to `publish/`. `{version}` is replaced with the mod version |
| `packages[].nexusName` | Name of the file on the Files tab, matched exactly. Optional when the mod page has one active file |
| `packages[].description` | Short description shown under the file (max 255 characters). Optional |
| `packages[].category` | `main` (default), `optional` or `miscellaneous` |
| `packages[].key` | Short name for `-Only`. Needed only with several packages |

The file must already exist on the mod page: upload the first version by hand, then use the script for updates. The file is plain JSON, so comments are not allowed.

**One-time setup**

1. Create a personal API key at <https://www.nexusmods.com/settings/api-keys>. The account needs edit rights on the mod.
2. Copy `.env.example` to `.env` and paste the key into `NEXUSMODS_API_KEY`. `.env` is git-ignored; never commit the key. Setting an environment variable of the same name works too, and takes precedence.

**Releasing**

1. Bump the version in `MWC_Localization_Core.cs` and `Properties/AssemblyInfo.cs`. The script reads the version from `MWC_Localization_Core.cs`.
2. Add a section for that version to [CHANGELOG.md](CHANGELOG.md), then commit:
   ```markdown
   ## 1.1.5
   - Fixed teletext page 188
   - Updated Korean translations
   ```
   The script sends the lines under the matching heading to NexusMods as the changelog, one entry per line. `## v1.1.5` and `## [1.1.5] - 2026-12-13` also match. If the version has no section, it warns and publishes without a changelog.
3. Check what would be published, without uploading:
   ```powershell
   .\publish.ps1 -DryRun
   ```
4. Publish. The script shows the files and changelog, then asks you to type `yes` before it uploads:
   ```powershell
   .\publish.ps1
   ```

Every zip is uploaded before any file on the page is updated, so a failed upload publishes nothing. The mod page version is updated to match.

| Option | Effect |
|---|---|
| `-DryRun` | Build and package only; upload nothing |
| `-Changelog "..."` | Use this text as the changelog instead of the changelog file |
| `-ChangelogFile <path>` | Read the changelog from a different file |
| `-Only <key>` | Publish just the package with that `key` |
| `-ArchivePreviousVersion` | Same as `archivePreviousVersion` in the config, for one run |
| `-Config <path>` | Use a config file other than `publish.config.json` |
| `-SkipBuild` | Package the DLL already in `dist/` instead of rebuilding |
| `-Force` | Skip the confirmation prompt and the "version already published" check |

The script stops if the DLL in `dist/` does not match the source version, or if NexusMods already lists that version. If one file publishes and the other fails, finish with `.\publish.ps1 -SkipBuild -Force -Only <key>`.
