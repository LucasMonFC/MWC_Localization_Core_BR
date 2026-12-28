#Requires -Version 5.1
<#
.SYNOPSIS
    Builds the mod, packages it, and uploads new versions of its NexusMods files.

.DESCRIPTION
    Runs locally because the build needs the game's managed DLLs. Uses the NexusMods v3 API
    (https://api.nexusmods.com/openapi.yaml):

      1. build.ps1 -Configuration Release -NoInstall (skip with -SkipBuild)
      2. write one zip per package listed in publish.config.json
      3. per zip: POST /uploads -> PUT to presigned URL -> POST /uploads/{id}/finalise -> poll
      4. per zip: POST /mod-files/{id}/versions
      5. POST /mods/{id}/changelogs                 (only with -Changelog)

    The API key is read from NEXUSMODS_API_KEY, either as an environment variable or from a
    git-ignored .env file next to this script (copy .env.example). Create a key at
    https://www.nexusmods.com/settings/api-keys. Never commit it.

.EXAMPLE
    .\publish.ps1 -DryRun
    Build and package, then preview the NexusMods target without uploading.

.EXAMPLE
    .\publish.ps1 -PackageOnly
    Build and package locally without contacting NexusMods.

.EXAMPLE
    .\publish.ps1
    Publish, taking the changelog from the section for this version in CHANGELOG.md.

.EXAMPLE
    .\publish.ps1 -Only BrazilianPortuguese -Force
    Re-run for one file after a partial failure.
#>
[CmdletBinding()]
param(
    # Changelog text for this version (one entry per line). Appended, never replaced, by the API.
    # Overrides the changelog file.
    [string]$Changelog,
    # Markdown file with one heading per version (e.g. "## 1.1.5"); the section for the version
    # being published becomes the changelog. Also settable as "changelogFile" in the config.
    [string]$ChangelogFile,
    # Publish only the package with this key (see publish.config.json) instead of all of them.
    [string]$Only,
    # Move the previous version of each file to the archive instead of leaving it to NexusMods.
    # Also settable as "archivePreviousVersion" in the config.
    [switch]$ArchivePreviousVersion,
    # Optional path to My Winter Car or its Managed directory.
    [string]$GameDir = $env:MWC_GAME_DIR,
    # Package the DLL already in dist/ instead of rebuilding.
    [switch]$SkipBuild,
    # Build and package, but upload nothing.
    [switch]$DryRun,
    # Build and package locally without contacting NexusMods. Useful before configuring a mod page.
    [switch]$PackageOnly,
    # Skip the confirmation prompt and the "version already published" check.
    [switch]$Force,
    # Which mod and which files to publish. Defaults to publish.config.json next to this script.
    [string]$Config
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2

$ApiBase = 'https://api.nexusmods.com/v3'
$AssemblyName = 'MWC_Localization_Core'
$MaxSinglePartBytes = 100MB

# ----------------------------------------------------------------- config --

function Get-Optional($Object, [string]$Name, $Default) {
    $property = $Object.PSObject.Properties[$Name]
    if ($property -and $null -ne $property.Value -and "$($property.Value)" -ne '') { return $property.Value }
    return $Default
}

if (-not $Config) { $Config = Join-Path $PSScriptRoot 'publish.config.json' }
if (-not (Test-Path -LiteralPath $Config)) { throw "Config file not found: '$Config'." }
$settings = Get-Content -Raw -LiteralPath $Config -Encoding UTF8 | ConvertFrom-Json

$GameDomain = [string](Get-Optional $settings 'gameDomain' 'mywintercar')
$ModId = [string](Get-Optional $settings 'modId' $null)
if (-not $PackageOnly -and $ModId -notmatch '^[0-9]+$') { throw "'modId' in $Config must be the number from the mod page URL." }
if (Get-Optional $settings 'archivePreviousVersion' $false) { $ArchivePreviousVersion = $true }

# One entry per file on the mod page; each becomes one zip.
$Packages = @()
foreach ($entry in @(Get-Optional $settings 'packages' @())) {
    $package = @{
        Key         = [string](Get-Optional $entry 'key' (Get-Optional $entry 'nexusName' 'default'))
        NexusName   = [string](Get-Optional $entry 'nexusName' '')
        Description = [string](Get-Optional $entry 'description' '')
        Category    = [string](Get-Optional $entry 'category' 'main')
        ZipTemplate = [string](Get-Optional $entry 'zipName' "$AssemblyName-{version}.zip")
        Content     = @(Get-Optional $entry 'content' @())
        Exclude     = @(Get-Optional $entry 'exclude' @())
    }
    if ($package.Content.Count -eq 0) { throw "Package '$($package.Key)' in $Config has no 'content'." }
    if ($package.NexusName -and $package.NexusName -notmatch "^[a-zA-Z0-9 _'().-]{1,50}$") {
        throw "nexusName '$($package.NexusName)' is not accepted by NexusMods (max 50 chars: letters, digits, space, _ ' ( ) . -)."
    }
    if ($package.Description.Length -gt 255) { throw "Description of package '$($package.Key)' is over 255 characters." }
    if (@('main', 'optional', 'miscellaneous') -notcontains $package.Category) {
        throw "Category '$($package.Category)' of package '$($package.Key)' must be main, optional or miscellaneous."
    }
    $Packages += $package
}
if ($Packages.Count -eq 0) { throw "$Config lists no packages." }
foreach ($field in 'Key', 'ZipTemplate') {
    if (@($Packages | ForEach-Object { $_[$field] } | Select-Object -Unique).Count -ne $Packages.Count) {
        throw "Packages in $Config must have distinct $(if ($field -eq 'Key') { 'key' } else { 'zipName' }) values."
    }
}
if ($Only) {
    $allKeys = ($Packages | ForEach-Object { $_.Key }) -join ', '
    $Packages = @($Packages | Where-Object { $_.Key -eq $Only })
    if ($Packages.Count -eq 0) { throw "No package with key '$Only' in $Config. Available: $allKeys" }
}

# --------------------------------------------------------------- settings --

# KEY=VALUE lines from .env next to this script (see .env.example). Real environment variables win.
$dotEnv = @{}
$dotEnvPath = Join-Path $PSScriptRoot '.env'
if (Test-Path -LiteralPath $dotEnvPath) {
    foreach ($line in Get-Content -LiteralPath $dotEnvPath) {
        $kv = [regex]::Match($line, '^\s*([A-Za-z_][A-Za-z0-9_]*)\s*=\s*(.*?)\s*$')
        if ($kv.Success) { $dotEnv[$kv.Groups[1].Value] = $kv.Groups[2].Value.Trim('"', "'") }
    }
}

function Get-Setting([string]$Name) {
    $value = [Environment]::GetEnvironmentVariable($Name)
    if (-not $value -and $dotEnv.ContainsKey($Name)) { $value = $dotEnv[$Name] }
    return $value
}

# ---------------------------------------------------------------- version --

$source = Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot "$AssemblyName.cs")
$m = [regex]::Match($source, 'override\s+string\s+Version\s*=>\s*"([^"]+)"')
if (-not $m.Success) { throw "Could not find the mod Version in $AssemblyName.cs." }
$version = $m.Groups[1].Value
if ($version -notmatch '^[a-zA-Z0-9.-]{1,50}$') { throw "Version '$version' is not accepted by NexusMods." }
Write-Host "Version: $version"

# -------------------------------------------------------------- changelog --

# Returns the lines under the heading for $Version ("## 1.1.5", "## v1.1.5", "## [1.1.5] - 2026-01-01"),
# up to the next heading of the same or a higher level, one entry per line with list markers removed.
function Get-ChangelogSection([string]$Path, [string]$Version) {
    $heading = '^(#{1,6})\s*\[?v?' + [regex]::Escape($Version) + '\]?(?![0-9A-Za-z.])'
    $level = 0
    $entries = @()
    foreach ($line in Get-Content -LiteralPath $Path -Encoding UTF8) {
        if ($level -eq 0) {
            $h = [regex]::Match($line, $heading)
            if ($h.Success) { $level = $h.Groups[1].Length }
            continue
        }
        $next = [regex]::Match($line, '^(#{1,6})\s')
        if ($next.Success -and $next.Groups[1].Length -le $level) { break }
        $entry = ($line -replace '^\s*(?:[-*+]\s+|#{1,6}\s+)', '').Trim()
        if ($entry) { $entries += $entry }
    }
    return ($entries -join "`n")
}

if (-not $Changelog) {
    if (-not $ChangelogFile) {
        $configured = Get-Optional $settings 'changelogFile' $null
        if ($configured) { $ChangelogFile = Join-Path (Split-Path -Parent (Resolve-Path -LiteralPath $Config)) $configured }
    }
    if ($ChangelogFile) {
        if (-not (Test-Path -LiteralPath $ChangelogFile)) { throw "Changelog file not found: '$ChangelogFile'." }
        $Changelog = Get-ChangelogSection $ChangelogFile $version
        if (-not $Changelog) {
            Write-Warning "No entries for version $version in '$ChangelogFile'; publishing without a changelog."
        }
    }
}
if ($Changelog.Length -gt 65535) { throw 'Changelog is over 65535 characters.' }

if ((Get-Command git -ErrorAction SilentlyContinue) -and (git -C $PSScriptRoot status --porcelain 2>$null)) {
    Write-Warning 'Working tree has uncommitted changes; the upload will include them.'
}

# ------------------------------------------------------------------ build --

if (-not $SkipBuild) {
    & (Join-Path $PSScriptRoot 'build.ps1') -Configuration Release -NoInstall -GameDir $GameDir
    if ($LASTEXITCODE -ne 0) { throw "Build failed (exit code $LASTEXITCODE)." }
}

$distDir = Join-Path $PSScriptRoot 'dist'
$dll = Join-Path $distDir "$AssemblyName.dll"
if (-not (Test-Path -LiteralPath $dll)) { throw "DLL not found at '$dll'." }

# Guards against packaging a stale DLL (e.g. -SkipBuild after a version bump).
$dllVersion = [System.Reflection.AssemblyName]::GetAssemblyName($dll).Version
if (-not "$dllVersion.".StartsWith("$version.")) {
    throw "dist DLL is version $dllVersion but the source says $version. Rebuild without -SkipBuild."
}

# ---------------------------------------------------------------- package --

Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem

$outDir = Join-Path $PSScriptRoot 'publish'
New-Item -ItemType Directory -Force -Path $outDir | Out-Null

foreach ($package in $Packages) {
    $files = @()
    foreach ($relative in $package.Content) {
        $path = Join-Path $distDir $relative
        if (-not (Test-Path -LiteralPath $path)) { throw "Package content not found: '$path'." }
        $files += @(Get-ChildItem -LiteralPath $path -Recurse -File)
    }
    $excludePaths = @()
    foreach ($exclude in $package.Exclude) {
        $normalized = ([string]$exclude -replace '\\', '/').Trim('/')
        if (-not $normalized -or [System.IO.Path]::IsPathRooted($normalized) -or $normalized -match '(^|/)\.\.(/|$)') {
            throw "Invalid exclude path '$exclude' in package '$($package.Key)'. Use a relative path inside dist/."
        }
        $excludePaths += $normalized
    }
    if ($excludePaths.Count -gt 0) {
        $files = @($files | Where-Object {
            $relativePath = $_.FullName.Substring($distDir.Length + 1) -replace '\\', '/'
            $excluded = $false
            foreach ($excludePath in $excludePaths) {
                if ($relativePath.Equals($excludePath, [System.StringComparison]::OrdinalIgnoreCase) -or
                    $relativePath.StartsWith($excludePath + '/', [System.StringComparison]::OrdinalIgnoreCase)) {
                    $excluded = $true
                    break
                }
            }
            -not $excluded
        })
    }
    if ($files.Count -eq 0) { throw "Package '$($package.Key)' contains no files after exclusions." }

    $package.ZipName = $package.ZipTemplate.Replace('{version}', $version)
    $zipPath = Join-Path $outDir $package.ZipName
    if (Test-Path -LiteralPath $zipPath) { Remove-Item -LiteralPath $zipPath -Force }

    # Written entry by entry: Compress-Archive on Windows PowerShell 5.1 stores '\' separators,
    # which some extractors and mod managers treat as part of the file name.
    $zip = [System.IO.Compression.ZipFile]::Open($zipPath, [System.IO.Compression.ZipArchiveMode]::Create)
    try {
        foreach ($f in $files) {
            $entryName = $f.FullName.Substring($distDir.Length + 1) -replace '\\', '/'
            [System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile(
                $zip, $f.FullName, $entryName, [System.IO.Compression.CompressionLevel]::Optimal) | Out-Null
        }
    } finally {
        $zip.Dispose()
    }

    $package.Bytes = [System.IO.File]::ReadAllBytes($zipPath)
    Write-Host ("Packaged {0} file(s) -> {1} ({2:N0} KB)" -f $files.Count, $zipPath, ($package.Bytes.Length / 1KB))
    if ($package.Bytes.Length -gt $MaxSinglePartBytes) {
        throw "$($package.ZipName) is over 100 MiB; NexusMods requires a multipart upload, which this script does not implement."
    }
}

if ($PackageOnly) {
    Write-Host ''
    Write-Host "Package-only mode: created $($Packages.Count) zip(s) in '$outDir'. Nothing was sent to NexusMods."
    return
}

# -------------------------------------------------------------------- API --

Add-Type -AssemblyName System.Net.Http
[System.Net.ServicePointManager]::SecurityProtocol =
    [System.Net.ServicePointManager]::SecurityProtocol -bor [System.Net.SecurityProtocolType]::Tls12

$apiKey = Get-Setting 'NEXUSMODS_API_KEY'
$http = New-Object System.Net.Http.HttpClient
$http.Timeout = [TimeSpan]::FromMinutes(15)
$http.DefaultRequestHeaders.UserAgent.ParseAdd('mwc-localization-core-publish/1.0')

function Invoke-Nexus {
    param([string]$Method, [string]$Path, $Body)

    $request = New-Object System.Net.Http.HttpRequestMessage ([System.Net.Http.HttpMethod]$Method), "$ApiBase$Path"
    if ($apiKey) { $request.Headers.TryAddWithoutValidation('apikey', $apiKey) | Out-Null }
    if ($null -ne $Body) {
        $json = $Body | ConvertTo-Json -Depth 5 -Compress
        $request.Content = New-Object System.Net.Http.StringContent $json, ([System.Text.Encoding]::UTF8), 'application/json'
    }

    $response = $http.SendAsync($request).GetAwaiter().GetResult()
    $text = $response.Content.ReadAsStringAsync().GetAwaiter().GetResult()
    if (-not $response.IsSuccessStatusCode) {
        throw "NexusMods API $Method $Path failed: $([int]$response.StatusCode) $($response.ReasonPhrase)`n$text"
    }
    if (-not $text) { return $null }

    $parsed = $text | ConvertFrom-Json
    if ($parsed.PSObject.Properties['data']) { return $parsed.data }
    return $parsed
}

# Uploads one zip and returns the upload ID once NexusMods has finished processing it.
function Send-Upload {
    param([string]$ZipName, [byte[]]$Bytes)

    # The MD5, Content-Disposition and Content-Type values are part of the presigned URL's signature;
    # storage answers 403 SignatureDoesNotMatch if any of them differs from what NexusMods signed.
    $md5 = [System.Security.Cryptography.MD5]::Create().ComputeHash($Bytes)
    $upload = Invoke-Nexus POST '/uploads' @{
        filename   = $ZipName
        size_bytes = $Bytes.Length
        md5        = -join ($md5 | ForEach-Object { $_.ToString('x2') })
    }

    $put = New-Object System.Net.Http.HttpRequestMessage ([System.Net.Http.HttpMethod]::Put), $upload.presigned_url
    $put.Content = New-Object System.Net.Http.ByteArrayContent (, $Bytes)
    $put.Content.Headers.TryAddWithoutValidation('Content-Disposition', "attachment; filename=`"$ZipName`"") | Out-Null
    $put.Content.Headers.ContentMD5 = $md5
    $put.Content.Headers.TryAddWithoutValidation('Content-Type', 'application/octet-stream') | Out-Null
    $putResponse = $http.SendAsync($put).GetAwaiter().GetResult()
    if (-not $putResponse.IsSuccessStatusCode) {
        $detail = $putResponse.Content.ReadAsStringAsync().GetAwaiter().GetResult()
        throw "Upload of $ZipName to storage failed: $([int]$putResponse.StatusCode) $($putResponse.ReasonPhrase)`n$detail"
    }

    $state = (Invoke-Nexus POST "/uploads/$($upload.id)/finalise").state
    for ($attempt = 0; $state -ne 'available'; $attempt++) {
        if ($attempt -ge 60) { throw "Upload $($upload.id) ($ZipName) was still '$state' after waiting." }
        Start-Sleep -Seconds ([Math]::Min(2 * [Math]::Pow(1.5, $attempt), 30))
        $state = (Invoke-Nexus GET "/uploads/$($upload.id)").state
    }
    return $upload.id
}

try {
    # The mod ID in the site URL is game-scoped; the write endpoints want the global one.
    $mod = Invoke-Nexus GET "/games/$GameDomain/mods/$ModId"
    Write-Host "Mod: $($mod.name) (currently $($mod.version))"
    if ($mod.version -eq $version -and -not $Force) {
        throw "NexusMods already lists version $version for this mod. Bump the version, or pass -Force."
    }

    if (-not $apiKey) {
        if ($DryRun) {
            Write-Host 'Dry run: NEXUSMODS_API_KEY is not set, so the target files were not resolved. Nothing uploaded.'
            return
        }
        throw 'NEXUSMODS_API_KEY is not set. Copy .env.example to .env and fill it in (https://www.nexusmods.com/settings/api-keys).'
    }

    $modFiles = @((Invoke-Nexus GET "/mods/$($mod.id)/files").mod_files | Where-Object { $_.is_active })
    foreach ($package in $Packages) {
        # Without a nexusName the mod must have a single active file, which is then the target.
        $matched = $modFiles
        if ($package.NexusName) { $matched = @($modFiles | Where-Object { $_.name -eq $package.NexusName }) }
        if ($matched.Count -ne 1) {
            $listing = ($modFiles | ForEach-Object { "  $($_.name)" }) -join "`n"
            $wanted = if ($package.NexusName) { "named '$($package.NexusName)'" } else { "(package '$($package.Key)' has no nexusName)" }
            throw "Expected exactly one active mod file $wanted, found $($matched.Count). Active files on the mod page:`n$listing"
        }
        $package.FileId = $matched[0].id
        $package.NexusName = $matched[0].name
    }

    Write-Host ''
    Write-Host "About to publish version $version to nexusmods.com/$GameDomain/mods/$ModId"
    foreach ($package in $Packages) {
        Write-Host "  $($package.NexusName) ($($package.FileId)) <- $($package.ZipName)"
    }
    Write-Host "  category          : $(($Packages | ForEach-Object { $_.Category } | Select-Object -Unique) -join ', ')"
    Write-Host "  previous versions : $(if ($ArchivePreviousVersion) { 'archived' } else { 'left to NexusMods' })"
    if ($Changelog) {
        Write-Host '  changelog         :'
        foreach ($line in $Changelog -split "`n") { Write-Host "    $line" }
    } else {
        Write-Host '  changelog         : none'
    }

    if ($DryRun) {
        Write-Host 'Dry run: nothing uploaded.'
        return
    }
    if (-not $Force -and (Read-Host "Type 'yes' to upload") -ne 'yes') {
        Write-Host 'Cancelled.'
        return
    }

    # Every zip is uploaded before any version is created, so a failed upload publishes nothing.
    foreach ($package in $Packages) {
        Write-Host "Uploading $($package.ZipName)..."
        $package.UploadId = Send-Upload $package.ZipName $package.Bytes
    }

    foreach ($package in $Packages) {
        try {
            $body = @{
                upload_id             = $package.UploadId
                name                  = $package.NexusName
                version               = $version
                file_category         = $package.Category
                update_mod_version    = $true
                archive_existing_file = [bool]$ArchivePreviousVersion
            }
            if ($package.Description) { $body.description = $package.Description }
            $created = Invoke-Nexus POST "/mod-files/$($package.FileId)/versions" $body
        } catch {
            throw "$($_.Exception.Message)`nFiles published before this one stay published. Retry the rest with: .\publish.ps1 -SkipBuild -Force -Only <key>"
        }
        Write-Host "Published $($package.NexusName) $version (file version ID $($created.version.id))."
    }

    if ($Changelog) {
        Invoke-Nexus POST "/mods/$($mod.id)/changelogs" @{ version = $version; changelog = $Changelog } | Out-Null
        Write-Host 'Changelog added.'
    }

    Write-Host "https://www.nexusmods.com/$GameDomain/mods/$ModId`?tab=files"
} finally {
    $http.Dispose()
}
