#Requires -Version 5.1
[CmdletBinding(PositionalBinding = $false)]
param(
    [ValidateSet('Release', 'Debug')]
    [string]$Configuration = 'Release',
    [string]$GameDir = $env:MSC_GAME_DIR,
    [string]$ModsDir = $env:MSC_MODS_DIR,
    [switch]$NoInstall,
    [Parameter(ValueFromRemainingArguments = $true)]
    [string[]]$MSBuildArgs
)

$ErrorActionPreference = 'Stop'
$windowsHost = [Environment]::OSVersion.Platform -eq [PlatformID]::Win32NT

function Get-SteamLibraryRoots {
    if ($windowsHost) {
        $roots = @(Get-ItemPropertyValue -Path 'HKCU:\Software\Valve\Steam' -Name SteamPath -ErrorAction SilentlyContinue)
    } else {
        $roots = @(
            "$HOME/.local/share/Steam", "$HOME/.steam/steam", "$HOME/.steam/root",
            "$HOME/.var/app/com.valvesoftware.Steam/.local/share/Steam",
            "$HOME/.var/app/com.valvesoftware.Steam/data/Steam"
        )
    }
    foreach ($root in $roots) {
        if (-not $root) { continue }
        $root
        $vdf = Join-Path $root 'steamapps/libraryfolders.vdf'
        if (Test-Path -LiteralPath $vdf) {
            $content = Get-Content -Raw -LiteralPath $vdf -Encoding UTF8
            foreach ($m in [regex]::Matches($content, '"path"\s+"([^"]+)"')) {
                $m.Groups[1].Value.Replace('\\', '\')
            }
        }
    }
}

function Find-MscGameDir {
    foreach ($lib in (Get-SteamLibraryRoots | Select-Object -Unique)) {
        $name = 'My Summer Car'
        $manifest = Join-Path $lib 'steamapps/appmanifest_516750.acf'
        if (Test-Path -LiteralPath $manifest) {
            $content = Get-Content -Raw -LiteralPath $manifest -Encoding UTF8
            $m = [regex]::Match($content, '"installdir"\s+"([^"/\\]+)"')
            if ($m.Success) { $name = $m.Groups[1].Value }
        }
        $candidate = Join-Path $lib "steamapps/common/$name/mysummercar_Data/Managed"
        if (Test-Path -LiteralPath (Join-Path $candidate 'Assembly-CSharp.dll')) {
            return $candidate
        }
    }
}

# MSBuild owns both copies, including when building directly from an IDE.
$project = Join-Path $PSScriptRoot 'MSC_Localization_Core.csproj'
$properties = @("-p:Configuration=$Configuration")
if (-not $GameDir) { $GameDir = Find-MscGameDir }
if ($GameDir) {
    if (Test-Path -LiteralPath (Join-Path $GameDir 'mysummercar_Data/Managed')) {
        $GameDir = Join-Path $GameDir 'mysummercar_Data/Managed'
    }
    $properties += "-p:GameDir=$((Get-Item -LiteralPath $GameDir).FullName)"
}
if ($ModsDir -and -not $NoInstall) {
    $properties += "-p:GameModsDir=$((Get-Item -LiteralPath $ModsDir).FullName)"
}
if ($NoInstall) { $properties += '-p:InstallMod=false' }

$msbuild = $null
if ($windowsHost) {
    $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe'
    if (Test-Path -LiteralPath $vswhere) {
        $msbuild = & $vswhere -latest -products '*' -version '[17.12,)' -requires Microsoft.Component.MSBuild `
            -find 'MSBuild\**\Bin\MSBuild.exe' | Select-Object -First 1
    }
}

if ($msbuild) {
    & $msbuild $project -restore @properties @MSBuildArgs
} else {
    $dotnet = Get-Command dotnet -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1 -ExpandProperty Source
    if (-not $dotnet -and (Test-Path -LiteralPath "$HOME/.dotnet/dotnet")) {
        $dotnet = "$HOME/.dotnet/dotnet"
    }
    if (-not $dotnet) { throw 'Install .NET SDK 9 or later, or Visual Studio 2022 17.12+ with MSBuild on Windows.' }
    & $dotnet build $project @properties @MSBuildArgs
}
exit $LASTEXITCODE
