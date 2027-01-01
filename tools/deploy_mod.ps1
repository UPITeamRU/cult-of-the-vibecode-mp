#requires -Version 5.1
<#
.SYNOPSIS
    Safe build, deploy, status, and rollback utility for COTL_MP_Steam.
.DESCRIPTION
    -Status  : Prints SHA-256 hashes of backup, built, and installed DLLs (read-only default).
    -Build   : Runs dotnet build + dotnet test on COTL-COOP.slnx.
    -Package : Builds a portable zip under local\release from the compiled DLLs and localization.
    -Deploy  : Ensures backup exists, copies built COTL_MP_Steam.dll + COTL_MP_Steam.Core.dll
               to the Steam game's BepInEx\plugins\COTL_MP_Steam folder, and verifies SHA-256.
    -Restore : Reverts the game install cleanly to backup\COTL_MP_Steam_orig\ and removes
               COTL_MP_Steam.Core.dll, verifying SHA-256 against backup.
#>
[CmdletBinding()]
param(
    [string]$GameDir = "C:\Program Files (x86)\Steam\steamapps\common\Cult of the Lamb",
    [string]$RepoDir = "",
    [ValidateSet("Release", "Debug")]
    [string]$BuildConfig = "Release",
    [switch]$Build,
    [switch]$Package,
    [switch]$Deploy,
    [switch]$Restore,
    [switch]$Status
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

if ([string]::IsNullOrWhiteSpace($RepoDir)) {
    $RepoDir = Split-Path -Parent $PSScriptRoot
}
if (-not ($Build -or $Package -or $Deploy -or $Restore -or $Status)) {
    $Status = $true
}
if ($Deploy -and $Restore) {
    throw "Cannot specify both -Deploy and -Restore."
}

$BackupDir = Join-Path $RepoDir "backup\COTL_MP_Steam_orig"
$BackupDll = Join-Path $BackupDir "COTL_MP_Steam.dll"
$BuiltDir = Join-Path $RepoDir "src\COTL_MP_Steam\bin\$BuildConfig\netstandard2.1"
$BuiltMainDll = Join-Path $BuiltDir "COTL_MP_Steam.dll"
$BuiltCoreDll = Join-Path $BuiltDir "COTL_MP_Steam.Core.dll"
$PluginDir = Join-Path $GameDir "BepInEx\plugins\COTL_MP_Steam"
$InstalledMainDll = Join-Path $PluginDir "COTL_MP_Steam.dll"
$InstalledCoreDll = Join-Path $PluginDir "COTL_MP_Steam.Core.dll"
$SlnPath = Join-Path $RepoDir "COTL-COOP.slnx"

function Get-OptionalHash {
    param([string]$Path)
    if (-not (Test-Path -LiteralPath $Path)) {
        return $null
    }
    return (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash
}

function Assert-GameNotRunning {
    $running = Get-Process -Name "Cult Of The Lamb" -ErrorAction SilentlyContinue
    if ($running) {
        throw "Cult Of The Lamb.exe is currently running (PID $($running[0].Id)). Close the game before modifying installed plugins."
    }
}

function Show-Status {
    $hBackup = Get-OptionalHash $BackupDll
    $hBuiltMain = Get-OptionalHash $BuiltMainDll
    $hBuiltCore = Get-OptionalHash $BuiltCoreDll
    $hInstMain = Get-OptionalHash $InstalledMainDll
    $hInstCore = Get-OptionalHash $InstalledCoreDll

    $state = "UNKNOWN"
    if ($hInstMain -and $hBackup -and ($hInstMain -eq $hBackup) -and (-not $hInstCore)) {
        $state = "ORIGINAL (matches backup)"
    }
    elseif ($hInstMain -and $hBuiltMain -and $hBuiltCore -and ($hInstMain -eq $hBuiltMain) -and ($hInstCore -eq $hBuiltCore)) {
        $state = "DEPLOYED (matches $BuildConfig build)"
    }
    elseif (-not $hInstMain) {
        $state = "NOT INSTALLED"
    }
    else {
        $state = "MODIFIED / MISMATCH"
    }

    Write-Output "=== COTL_MP_Steam Deployment Status ==="
    Write-Output "State              : $state"
    Write-Output "Backup DLL         : $BackupDll"
    Write-Output "  SHA-256          : $(if ($hBackup) { $hBackup } else { '<missing>' })"
    Write-Output "Built Main DLL     : $BuiltMainDll"
    Write-Output "  SHA-256          : $(if ($hBuiltMain) { $hBuiltMain } else { '<missing>' })"
    Write-Output "Built Core DLL     : $BuiltCoreDll"
    Write-Output "  SHA-256          : $(if ($hBuiltCore) { $hBuiltCore } else { '<not built>' })"
    Write-Output "Installed Main DLL : $InstalledMainDll"
    Write-Output "  SHA-256          : $(if ($hInstMain) { $hInstMain } else { '<missing>' })"
    Write-Output "Installed Core DLL : $InstalledCoreDll"
    Write-Output "  SHA-256          : $(if ($hInstCore) { $hInstCore } else { '<none>' })"
}

if ($Build) {
    Write-Output "[deploy] Building $SlnPath ($BuildConfig)..."
    & dotnet build $SlnPath -c $BuildConfig --nologo "-p:GameDir=$GameDir"
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet build failed with exit code $LASTEXITCODE"
    }
    Write-Output "[deploy] Running Layer 1 unit/chaos tests..."
    & dotnet test $SlnPath -c $BuildConfig --no-build --nologo
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet test failed with exit code $LASTEXITCODE"
    }
    & (Join-Path $PSScriptRoot 'verify_patches.ps1') -GameDir $GameDir -BuildConfig $BuildConfig
}

if ($Package -or $Deploy) {
    foreach ($dll in $BuiltMainDll, $BuiltCoreDll) {
        if (!(Test-Path -LiteralPath $dll -PathType Leaf)) { throw "Missing $dll. Run with -Build first." }
    }
}

if ($Package) {
    $languagePath = 'Assets\Localization\English.language'
    $language = Join-Path $BackupDir $languagePath
    if (!(Test-Path -LiteralPath $language)) { $language = Join-Path $RepoDir "COTL_MP_Steam\$languagePath" }
    if (!(Test-Path -LiteralPath $language)) { $language = Join-Path $PluginDir $languagePath }
    if (!(Test-Path -LiteralPath $language)) { throw "Missing original localization $languagePath" }
    $releaseDir = Join-Path $RepoDir 'local\release'
    New-Item -ItemType Directory -Force -Path $releaseDir | Out-Null
    $protocolFile = Join-Path $RepoDir 'src\COTL_MP_Steam\COTL_MP_Steam\Net\Protocol.cs'
    if ((Get-Content -Raw -LiteralPath $protocolFile) -notmatch 'const ushort Version\s*=\s*(\d+)') { throw "Missing protocol version" }
    $zipPath = Join-Path $releaseDir "COTL-COOP-protocol$($Matches[1]).zip"
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $tmpPath = Join-Path $releaseDir ([IO.Path]::GetRandomFileName())
    $archive = [IO.Compression.ZipFile]::Open($tmpPath, 'Create')
    try {
        foreach ($dll in $BuiltMainDll, $BuiltCoreDll) {
            [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $dll, "COTL_MP_Steam/$([IO.Path]::GetFileName($dll))") | Out-Null
        }
        [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $language, 'COTL_MP_Steam/Assets/Localization/English.language') | Out-Null
    } finally { $archive.Dispose() }
    Move-Item -LiteralPath $tmpPath -Destination $zipPath -Force
    Write-Output "[package] $zipPath"
}

if ($Deploy) {
    Assert-GameNotRunning
    if (-not (Test-Path -LiteralPath $PluginDir)) {
        New-Item -ItemType Directory -Force -Path $PluginDir | Out-Null
    }
    # Auto-backup original if backup does not exist yet (never overwrite existing backup!)
    if (-not (Test-Path -LiteralPath $BackupDll)) {
        if (Test-Path -LiteralPath $InstalledMainDll) {
            New-Item -ItemType Directory -Force -Path $BackupDir | Out-Null
            Copy-Item -LiteralPath $InstalledMainDll -Destination $BackupDll -Force
            Write-Output "[deploy] Created original backup at $BackupDll"
        }
    }

    $srcMainHash = Get-OptionalHash $BuiltMainDll
    Copy-Item -LiteralPath $BuiltMainDll -Destination $InstalledMainDll -Force
    $dstMainHash = Get-OptionalHash $InstalledMainDll
    if ($srcMainHash -ne $dstMainHash) {
        throw "SHA-256 verification failed after copying COTL_MP_Steam.dll!"
    }
    Write-Output "[deploy] Deployed COTL_MP_Steam.dll (SHA-256: $dstMainHash)"

    if (Test-Path -LiteralPath $BuiltCoreDll) {
        $srcCoreHash = Get-OptionalHash $BuiltCoreDll
        Copy-Item -LiteralPath $BuiltCoreDll -Destination $InstalledCoreDll -Force
        $dstCoreHash = Get-OptionalHash $InstalledCoreDll
        if ($srcCoreHash -ne $dstCoreHash) {
            throw "SHA-256 verification failed after copying COTL_MP_Steam.Core.dll!"
        }
        Write-Output "[deploy] Deployed COTL_MP_Steam.Core.dll (SHA-256: $dstCoreHash)"
    }
    Show-Status
}

if ($Restore) {
    Assert-GameNotRunning
    if (-not (Test-Path -LiteralPath $BackupDll)) {
        throw "Original backup DLL not found: $BackupDll"
    }
    $bakHash = Get-OptionalHash $BackupDll
    New-Item -ItemType Directory -Force -Path $PluginDir | Out-Null
    Copy-Item -LiteralPath $BackupDll -Destination $InstalledMainDll -Force
    if (Test-Path -LiteralPath $InstalledCoreDll) {
        Remove-Item -LiteralPath $InstalledCoreDll -Force
    }
    $restoredHash = Get-OptionalHash $InstalledMainDll
    if ($bakHash -ne $restoredHash) {
        throw "SHA-256 verification failed after restoring original COTL_MP_Steam.dll!"
    }
    Write-Output "[deploy] Restored original COTL_MP_Steam.dll (SHA-256: $restoredHash)"
    Show-Status
}

if ($Status -and -not $Deploy -and -not $Restore) {
    Show-Status
}
