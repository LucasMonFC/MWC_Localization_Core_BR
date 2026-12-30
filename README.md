# MWC Localization Core BR

This MSCLoader mod translates My Winter Car, including menus, HUD text, PlayMaker strings, TV pages and supported community mods. The repository includes a Brazilian Portuguese language pack and the C# source for the plugin.

[Download the Brazilian Portuguese pack on NexusMods](https://www.nexusmods.com/mywintercar/mods/213) · [Original project on NexusMods](https://www.nexusmods.com/mywintercar/mods/197) · [My Summer Car branch](https://github.com/LucasMonFC/MWC_Localization_Core_BR/tree/MSC_Localization_Core_BR)

## Install the pack

1. Install MSCLoader for My Winter Car and close the game.
2. Extract the release ZIP into the `Mods` folder used by MSCLoader. Keep the DLL directly in `Mods` and the pack under `Assets/MWC_Localization_Core_BR`.
3. Launch the game and check the main menu. Use the mod settings to change the reload key, toggle expanded subtitles or enable detailed logging.

### File structure

```text
Mods/
├── MWC_Localization_Core.dll
└── Assets/
    └── MWC_Localization_Core_BR/
        ├── config.txt                 Language, fonts and layout
        ├── translate.txt              Main game translations
        ├── translate_msc.txt          Optional base from My Summer Car
        ├── translate_mod.txt          Optional community mod text
        ├── translate_magazine.txt     Optional Yellow Pages keywords
        ├── translate_teletext.txt     Optional TV news and chat
        ├── expanded_subtitles.txt     Optional timed subtitles
        ├── fonts.unity3d              Required for custom font mappings
        └── texture/                   Optional ZIP files with replacement PNGs
```

The source distribution includes textures. The Brazilian Portuguese release ZIP excludes `texture/`.

## Create a language pack

1. Copy [the example pack](dist/Assets/MWC_Localization_Core_BR/) to a working folder. A minimal pack needs `config.txt` with language settings and `translate.txt` with at least one entry.
2. Edit UTF-8 files in that folder. Preserve the source text on the left of each `=`. Remove unused optional files before the first load. Omit font mappings if you use the original fonts.
3. Copy the pack into the installed assets folder shown above. The folder name stays `MWC_Localization_Core_BR` even if you change the language.
4. [Check the pack in the game](#live-reload-and-logging). Test in the main menu and in GAME. For further edits, save the installed files and press **F8**. Changes made only to the repository's `dist/` folder are invisible to a running game.

## Configuration (config.txt)

### Language and fonts

Place language settings before any optional sections. Under `[FONTS]`, put the original font name on the left and the asset name in `fonts.unity3d` on the right.

```ini
LANGUAGE_NAME = Português
LANGUAGE_CODE = pt-BR

[FONTS]
FugazOne-Regular = FugazOne-Regular
Dosis-SemiBold = Dosis-SemiBold
Dosis-SemiBold LowCase = Dosis-SemiBold LowCase
BLUEHIGD = BLUEHIGD
```

The Brazilian Portuguese bundle keeps the game's original casing. Item names and interaction prompts use the uppercase `FugazOne-Regular`. Subtitles use the mixed-case `Dosis-SemiBold LowCase`. Keep the two Dosis mappings separate. When updating the bundle, install the matching `config.txt` and restart the game.

A repeated language field or font key uses the last definition and produces a warning. The loader checks the asset names inside Unity. A missing mapped font prevents F8 from replacing a working pack.

### Texture replacements

Place ZIP files directly under `Mods/Assets/MWC_Localization_Core_BR/texture/`. For each replacement, give the PNG its original Unity texture name, for example `drivers_lincence.png` for the main menu. The loader matches material slots such as `_MainTex`, `_EmissionMap`, `_BumpMap` and `_SpecGlossMap`. It also reapplies textures on supported PlayMaker screens as their contents change.

**Ativar substituição de texturas** controls texture replacement. Enable **Carregar texturas de mods** to include textures from other mods. Press F8 or reload the scene to apply the settings.

## Translation files

### Exact translations

When several files define the same global key, the loader uses `translate.txt` first, then `translate_msc.txt`, then `translate_mod.txt`. A mod can add new translations while preserving the game's wording. Removing a key from the main file and pressing F8 reveals the next available translation. An empty translation still counts as a definition.

```ini
# One entry per line
NEW GAME = NOVO JOGO
MONDAY = SEGUNDA
MAKSU\nTÄYNNÄ = PAGAMENTO\nCOMPLETO
A\=B = A\=B
```

- Start a comment line with `#` or `//`. The first unescaped `=` separates key and value. Use `\=` for a literal equals sign and `\n` for a line break on either side.
- Exact lookup uppercases the key and removes spaces, tabs and line breaks. `New Game` and `NEWGAME` refer to the same entry. Within a file the last definition wins. Conflicting values produce a warning.
- In a plain entry, the loader removes a single space after `=`. It preserves two or more leading spaces and any trailing spaces. An empty value can intentionally hide a label and produces a warning.

### Dynamic text and placeholders

Use a pattern if part of the source changes. Keep the original punctuation, spaces and line breaks between parameters.

```ini
Buy {0} ({1} mk) = COMPRAR {0} ({1} MK)
Factory: {0} / verified parts = Fábrica: {0} / peças verificadas
Factory: {0} = Fábrica: {0}
Empty {0} = VAZIO
```

The source must start numbering at `{0}` and continue in order through at most `{19}`. Separate parameters with literal text. The translation may reorder, repeat or omit them. It can only reference indices present in the source. A capture can itself resolve to an exact translation. For example, `Buy Milk (20 mk)` produces `COMPRAR LEITE (20 MK)` if the pack includes `MILK = LEITE`.

Identical source patterns in the three global files follow the same priority as exact translations. Distinct mod patterns are tried before the main file's patterns, followed by MSC. This lets a mod handle both values of `Rear Axle {0} - {1}` before the game tries `Rear Axle {0}`. Within a file, more fixed characters win. A tie favors the later line. In the example above, both `Factory` rules can match `Factory: A / verified parts`. The more specific rule translates the full phrase. Avoid patterns that consist solely of `{0}` because they match every input.

The plugin can also use the fixed pieces around a single `{0}` in a targeted PlayMaker `BuildString` action. Those pieces stay separate from ordinary translations, so `package - {0} left` can end in `RESTANTE` while the standalone control `LEFT` remains `ESQUERDA`.

### Yellow Pages and classifieds

`translate_magazine.txt` applies only to object paths starting with `CARPARTS/PARTSYSTEM/PostSystem/` or `Sheets/YellowPagesMagazine/`. Matching lookups try the magazine entries first, then the global dictionary.

```ini
PHONE = FONE
Studded tires on 13" rims = Pneus cravados 13"
```

The plugin derives two price-line fragments from `PHONE`. It drops `h.` and replaces `,- puh.` with ` MK, FONE -` in this example. These abbreviations are restricted to the same paths.

### TV and teletext

Use `translate_teletext.txt` for news, TV chat and other pages. Put entries under a named section such as `[day]` or `[kotimaa]`. For a multiline entry, put `=` on its own line between the original and translated blocks and leave a blank line before the next entry.

```ini
[day]
MAANANTAI = SEGUNDA
TIISTAI = TERÇA

[kotimaa]
Long news
Headline here
=
Manchete
em duas linhas
```

Sections organize the file. The plugin combines them into one lookup table, so use distinct keys across sections. It trims each source line and preserves internal line breaks. TV arrays check this table first and then try the global exact dictionary. Single-line patterns from this file join the global pattern list last.

### Expanded audio subtitles

Enable **Ativar legendas expandidas** to load `expanded_subtitles.txt`. Each caption uses one line with five fields. `CLIP` matches `AudioClip.name` and `OBJECT` matches the GameObject name of an `AudioSource`. The text after the fourth `|` is the caption.

```text
# TYPE|name|start in seconds|duration in seconds|localized text
CLIP|example_audio_clip|0|2.5|Primeira legenda
CLIP|example_audio_clip|2.5|0|Segunda legenda

OVERHEAD|OBJECT|example_speaker
OBJECT|example_speaker|0|2|Olá!
```

Use finite, nonnegative times with a decimal point. A duration of `0` keeps the caption visible until the next segment or the end of the clip. `OVERHEAD` selects a clip or object for captions above the source. It needs matching caption records.

## Text adjustments (optional)

Add `[POSITION_ADJUSTMENTS]` to `config.txt` to change text placement, size, spacing and width. Use a decimal point regardless of your computer’s regional settings. Commas separate the fields. All numbers must be finite.

### Configuration

```ini
[POSITION_ADJUSTMENTS]
Conditions = X,Y,Z[,FontSize,LineSpacing,WidthScale]
```

### Condition syntax

| Condition | Matches When |
|-----------|--------------|
| `Contains(path)` | Path contains text |
| `EndsWith(path)` | Path ends with text |
| `StartsWith(path)` | Path starts with text |
| `Equals(path)` | Path exactly matches |
| `!Contains(path)` | Path excludes this text |
| `GameObjectEquals(path)` | Move the GameObject with this exact path. Only X, Y and Z apply. |

Use a Unity object inspector to find the full, case-sensitive path. Combine conditions with `&` to require all of them. Place the most specific TextMesh rule first. The first matching rule wins. An invalid condition rejects the entire rule to avoid moving unrelated objects. Use at most one `GameObjectEquals` per rule and keep it positive.

### Examples

```ini
# Shift HUD labels down by 0.05
Contains(GUI/HUD/) & EndsWith(/HUDLabel) = 0,-0.05,0

# Increase the width by 20%
Contains(Systems/Narrow/Text) = 0,0,0,,,1.2

# Set position, size, line spacing and width
Contains(GUI/Menu/Title) = 0,0.1,0,0.12,1.0,1.3

# Adjust position and width while leaving row labels alone
Contains(PERAPORTTI/ActiveFunctions/ATMs/) & !Contains(/Row) & EndsWith(/Text) = 0,0.25,0,,,0.9

# Move the whole list once
GameObjectEquals(Sheets/Magazine/List) = 0,-0.002,0
```

### Parameter format

| Parameter | Type | Purpose | Example Values |
|-----------|------|---------|----------------|
| **X** | Required | Horizontal offset (+ right, - left) | `0`, `0.5`, `-0.3` |
| **Y** | Required | Vertical offset (+ up, - down) | `0`, `0.25`, `-0.05` |
| **Z** | Required | Depth offset (rarely needed) | `0` |
| **FontSize** | Optional | Character size (TextMesh.characterSize) | `0.1`, `0.15`, `0.2` |
| **LineSpacing** | Optional | Line spacing multiplier | `1.0`, `1.2`, `0.8` |
| **WidthScale** | Optional | Character width scale (transform.localScale.x) | `1.0`, `1.2` (wider), `0.8` (narrower) |

Leave optional parameters empty to retain their current values. For example, `0,0,0,,1.2` skips FontSize and sets LineSpacing.

### Testing position adjustments

The mod records each adjusted object's original position. For text it also saves the original font size, line spacing and scale. Press **F8** after editing a rule to restore those values and apply the new offsets once. If a sheet moves after you open it, include its object path and the steps to reproduce the movement in your issue.

## Creating custom fonts

Import TrueType or OpenType fonts into Unity 5.0.0f4 and build an AssetBundle for the game's platform, typically Windows Standalone. Name the bundle `fonts.unity3d` and place it next to `config.txt`. Match each asset name to the right-hand value in `[FONTS]`. Restart the game after rebuilding the bundle because the loader keeps it in memory across F8 reloads.

## Testing and development

### Live reload and logging

Press **F8** after saving the installed configuration and translation files. You can change the key under **Recarregar traduções** in MSCLoader.

- At startup the plugin applies the usable parts of the pack. Enable warnings and errors to see validation details in the console. You can fix the files and retry with F8.
- During F8, the plugin reads and validates the candidate pack and font mappings before replacing the active translations. A read or validation error cancels the update. A warning allows it to proceed.
- If a previously loaded optional translation file disappears, the loader treats that as a failed edit. Restore the file and press F8 again. To remove a file intentionally, start a new session with that file omitted.
- The plugin reuses the original text of a label while it still displays the last translation. Editing `NEW GAME` can update an already translated menu label. Removing the translation restores the original if no other rule applies. If the game writes new text, the new text becomes the source.
- A successful reload updates the scene in batches. Wait for the progress bar to finish. For text generated on demand, trigger the action again or reopen the screen.

Open the mod's settings in MSCLoader and enable the options you need. Look for `[MWC_LC]` in its console.

| Option | What it shows |
|---|---|
| **Mostrar avisos / erros no console** | Details of conflicts, malformed entries and missing assets, including file and line where available |
| **Mostrar mensagens de depuração no console** | Load counts, translation passes and integration status |

The first time the main menu opens, the console shows the language, font mappings and position adjustment counts. Enable debug logging to see translation counts, the reload key and F8 reload status. If a reload fails, the progress bar shows the first error even when console logging is disabled.

Check the console for file names and line numbers. After fixing any errors, press **F8** again. Check fonts, textures and text placement on the screens that use them.

### Integrating a community mod

Start with a distinctive label in `translate_mod.txt`. A normal scene TextMesh may only need a file entry.

```ini
OPEN / CLOSE TRAILER = ABRIR / FECHAR REBOQUE
```

Test the label when the screen opens, when its state changes and again after F8. If a mod rewrites it every frame or uses a custom renderer, identify the code or PlayMaker action that produces the displayed text.

- For a PlayMaker action, register its object path, FSM, state, action index and source text in [FsmTextHook.BuiltInTargets.cs](FsmTextHook.BuiltInTargets.cs). Use one `AddTargetRule` per source and include each translation in the pack.
- For a C# method, follow `TryInstallSirkkaHook` in [ModTextTranslator.cs](ModTextTranslator.cs). Resolve the optional type and method signature, install the Harmony patch once, and track resolution in `InitialPass` and `IsComplete`. Keep the original output when the translation is missing.

For example, SirkkaLegacy selects a language in `L(pl, en, fi)`. Its postfix looks up the English argument (`__1`) with a mod-specific prefix. The language method has no GameObject path.

```csharp
private static void AfterSirkkaLanguage(string __1, ref string __result)
{
    if (activeTranslations != null && !string.IsNullOrEmpty(__1)
        && activeTranslations.TryGetExact("SirkkaLegacy:" + __1, null, out string translated))
        __result = translated;
}
```

Add the matching key to `translate_mod.txt`.

```ini
SirkkaLegacy:Check the mailbox at your apartment. = Confira a caixa de correio do seu apartamento.
```

The hook adds the prefix. An arbitrary prefix in the file alone will not scope a translation. Pass the actual object path to `TryGetExact` or `TryTranslate` whenever you have one. Rebuild the DLL after changing code. Test both with and without the optional mod installed.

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

`publish.ps1` builds Release with `-NoInstall`, leaves the game folder untouched and packages the DLL together with `Assets/MWC_Localization_Core_BR` for the [Brazilian Portuguese NexusMods page](https://www.nexusmods.com/mywintercar/mods/213). The `texture` subfolder is excluded from the ZIP. Publishing uploads a new version of an existing active file. The first file must already be on the page.

Run this local packaging check without contacting NexusMods.

```powershell
./publish.ps1 -PackageOnly
```

The zip is written to the ignored `publish/` folder. To publish, create a [NexusMods API key](https://www.nexusmods.com/settings/api-keys), copy `.env.example` to `.env`, and fill in `NEXUSMODS_API_KEY`. The `.env` file is ignored by Git. Add a section for the release version from `MWC_Localization_Core.cs` to `CHANGELOG.md`, then review the target and package with a dry run.

```powershell
./publish.ps1 -DryRun
```

When the preview is correct, run `./publish.ps1`. The script asks for confirmation before uploading. `publish.config.json` controls the mod ID, package contents and output zip name. `-SkipBuild`, `-Only <key>`, `-Force`, and `-ArchivePreviousVersion` are available for maintainer recovery and release options. See `Get-Help ./publish.ps1 -Full`.
