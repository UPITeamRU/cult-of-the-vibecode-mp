#requires -Version 5.1
<#
.SYNOPSIS
    Isolated 1-PC Host + 1-3 Guest sandbox launcher for COTL-COOP Layer 2 QA.
.DESCRIPTION
    Prepares read-only junction/hardlink sandboxes under local/sandbox/{host,guest,guest2,guest3}
    with stripped boot.config (removing single-instance=), isolated saves_root,
    isolated BepInEx configs/logs, optional tools/udp_chaos_proxy.py, strict PID
    tracking, log/exception auditing, and tools/flight_diff.py verification.

    NEVER modifies the Steam game install or the user's AppData\LocalLow saves.
#>
[CmdletBinding()]
param(
    [string]$GameDir = "C:\Program Files (x86)\Steam\steamapps\common\Cult of the Lamb",
    [string]$RepoDir = "",
    [string]$SandboxRoot = "",
    [ValidateSet("Release", "Debug")]
    [string]$BuildConfig = "Release",
    [switch]$PrepareOnly,
    [ValidateSet("S01_HandshakeAndBaseSync","S00_MainMenu","S02_BaseDoors","S03_DungeonEntry","S04_Revive","S05_CultReturn","S06_BaseResources","S07_EnemyVisibility","S08_PartyJoin","S09_PentagramReturn","S10_CoopActivities","S11_FirstSnow","S12_PartyDungeon")]
    [string]$Scenario = "S01_HandshakeAndBaseSync",
    [ValidateRange(2,4)][int]$PartySize = 3,
    [switch]$Chaos,
    [double]$RttMs = 120.0,
    [double]$JitterMs = 25.0,
    [double]$LossPct = 5.0,
    [double]$ReorderPct = 5.0,
    [double]$DupPct = 2.0,
    [int]$Seed = 2027,
    [int]$TimeoutSeconds = 150,
    [string]$SaveFixtureDir = "",
    [ValidateRange(0,9)][int]$SaveSlot = 0,
    [switch]$KeepRunning
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

if ([string]::IsNullOrWhiteSpace($RepoDir)) {
    $RepoDir = Split-Path -Parent $PSScriptRoot
}
if ([string]::IsNullOrWhiteSpace($SandboxRoot)) {
    $SandboxRoot = Join-Path $RepoDir "local\sandbox"
}

$HostPort = 27770
$GuestPort = 27771
$ProxyHostPort = 27772
$ProxyGuestPort = 27773
$HostBridgePort = 27801
$GuestBridgePort = 27802
$LockFile = Join-Path $SandboxRoot ".slot.lock"

function Assert-PathInsideSandbox {
    param([string]$TargetPath, [string]$AllowedRoot)
    $fullTarget = [System.IO.Path]::GetFullPath($TargetPath)
    $fullRoot = [System.IO.Path]::GetFullPath($AllowedRoot).TrimEnd('\') + '\'
    if (-not $fullTarget.StartsWith($fullRoot, [System.StringComparison]::OrdinalIgnoreCase)) {
        throw "Refusing write outside sandbox root: $fullTarget"
    }
}

function Acquire-SlotLock {
    New-Item -ItemType Directory -Force -Path $SandboxRoot | Out-Null
    $script:slotLock = [System.IO.File]::Open($LockFile, 'OpenOrCreate', 'ReadWrite', 'None')
}

function Release-SlotLock {
    if ($script:slotLock) { $script:slotLock.Dispose() }
}

function Ensure-Junction {
    param([string]$LinkPath, [string]$TargetPath)
    Assert-PathInsideSandbox -TargetPath $LinkPath -AllowedRoot $SandboxRoot
    if (-not (Test-Path $TargetPath)) {
        throw "Missing source directory for junction: $TargetPath"
    }
    if (Test-Path $LinkPath) {
        $item = Get-Item -LiteralPath $LinkPath -Force
        if ($item.LinkType -eq 'Junction' -and $item.Target -contains $TargetPath) {
            return
        }
        throw "Unexpected existing directory or junction at $LinkPath"
    }
    New-Item -ItemType Junction -Path $LinkPath -Target $TargetPath | Out-Null
}

function Ensure-HardLinkOrCopy {
    param([string]$LinkPath, [string]$SourcePath)
    Assert-PathInsideSandbox -TargetPath $LinkPath -AllowedRoot $SandboxRoot
    if (-not (Test-Path $SourcePath)) {
        throw "Missing source file: $SourcePath"
    }
    if (Test-Path $LinkPath) {
        $existingFile = Get-Item -LiteralPath $LinkPath
        $sourceFile = Get-Item -LiteralPath $SourcePath
        if ($existingFile.Length -eq $sourceFile.Length -and $existingFile.LastWriteTimeUtc -eq $sourceFile.LastWriteTimeUtc) { return }
        Remove-Item -Force -LiteralPath $LinkPath
    }
    try {
        New-Item -ItemType HardLink -Path $LinkPath -Target $SourcePath | Out-Null
    }
    catch {
        Copy-Item -LiteralPath $SourcePath -Destination $LinkPath -Force
    }
}

function Write-StrippedBootConfig {
    param([string]$SourceBootConfig, [string]$DestBootConfig)
    Assert-PathInsideSandbox -TargetPath $DestBootConfig -AllowedRoot $SandboxRoot
    if (Test-Path $DestBootConfig) {
        Remove-Item -Force -LiteralPath $DestBootConfig
    }
    $lines = Get-Content -LiteralPath $SourceBootConfig
    $filtered = @()
    foreach ($line in $lines) {
        if ($line -match "^\s*single-instance\s*=") {
            continue
        }
        $filtered += $line
    }
    [System.IO.File]::WriteAllLines($DestBootConfig, $filtered, (New-Object System.Text.UTF8Encoding($false)))
}

function Prepare-SandboxInstance {
    param(
        [string]$Role,
        [string]$ModOutDir,
        [string]$ModAssetsDir
    )
    $instDir = Join-Path $SandboxRoot $Role
    $dataDir = Join-Path $instDir "Cult Of The Lamb_Data"
    $bepDir = Join-Path $instDir "BepInEx"
    $logsDir = Join-Path $instDir "logs"
    $savesRoot = Join-Path $instDir "saves_root"

    New-Item -ItemType Directory -Force -Path $instDir, $dataDir, $bepDir, $logsDir, (Join-Path $savesRoot "saves"), (Join-Path $savesRoot "backup") | Out-Null

    # Read-only directory junctions (multi-GB game assets untouched)
    Ensure-Junction -LinkPath (Join-Path $instDir "MonoBleedingEdge") -TargetPath (Join-Path $GameDir "MonoBleedingEdge")
    foreach ($sub in @("Managed", "Plugins", "Resources", "StreamingAssets")) {
        Ensure-Junction -LinkPath (Join-Path $dataDir $sub) -TargetPath (Join-Path $GameDir "Cult Of The Lamb_Data\$sub")
    }

    # Hardlink root executables/DLLs (or copy fallback across volumes)
    foreach ($rootFile in @("Cult Of The Lamb.exe", "UnityPlayer.dll", "UnityCrashHandler64.exe", "winhttp.dll", ".doorstop_version")) {
        $src = Join-Path $GameDir $rootFile
        if (Test-Path $src) {
            Ensure-HardLinkOrCopy -LinkPath (Join-Path $instDir $rootFile) -SourcePath $src
        }
    }

    # Hardlink all top-level Data files EXCEPT boot.config
    $srcDataDir = Join-Path $GameDir "Cult Of The Lamb_Data"
    Get-ChildItem -LiteralPath $srcDataDir -File | ForEach-Object {
        if ($_.Name -ieq "boot.config") {
            return
        }
        Ensure-HardLinkOrCopy -LinkPath (Join-Path $dataDir $_.Name) -SourcePath $_.FullName
    }

    # Private writable boot.config with single-instance= stripped!
    Write-StrippedBootConfig -SourceBootConfig (Join-Path $srcDataDir "boot.config") -DestBootConfig (Join-Path $dataDir "boot.config")

    # Private steam_appid.txt and doorstop_config.ini
    Copy-Item -LiteralPath (Join-Path $GameDir "steam_appid.txt") -Destination (Join-Path $instDir "steam_appid.txt") -Force
    Copy-Item -LiteralPath (Join-Path $GameDir "doorstop_config.ini") -Destination (Join-Path $instDir "doorstop_config.ini") -Force

    # Private writable BepInEx layout
    foreach ($sub in @("core", "config", "patchers")) {
        $srcBep = Join-Path $GameDir "BepInEx\$sub"
        $dstBep = Join-Path $bepDir $sub
        if (Test-Path $srcBep) {
            New-Item -ItemType Directory -Force -Path $dstBep | Out-Null
            Copy-Item -Path (Join-Path $srcBep "*") -Destination $dstBep -Recurse -Force
        }
    }

    $pluginsDst = Join-Path $bepDir "plugins"
    New-Item -ItemType Directory -Force -Path $pluginsDst | Out-Null

    # Copy COTL_API plugin
    $cotlApiSrc = Join-Path $GameDir "BepInEx\plugins\io.github.xhayper.COTL_API"
    if (Test-Path $cotlApiSrc) {
        $cotlApiDst = Join-Path $pluginsDst "io.github.xhayper.COTL_API"
        New-Item -ItemType Directory -Force -Path $cotlApiDst | Out-Null
        Copy-Item -Path (Join-Path $cotlApiSrc "*") -Destination $cotlApiDst -Recurse -Force
    }

    # Deploy built COTL_MP_Steam.dll + COTL_MP_Steam.Core.dll + Assets into sandbox ONLY
    $modDst = Join-Path $pluginsDst "COTL_MP_Steam"
    New-Item -ItemType Directory -Force -Path $modDst | Out-Null
    $builtDll = Join-Path $ModOutDir "COTL_MP_Steam.dll"
    if (-not (Test-Path $builtDll)) {
        throw "Built mod DLL not found: $builtDll. Run 'dotnet build COTL-COOP.slnx -c $BuildConfig' first."
    }
    Copy-Item -LiteralPath $builtDll -Destination (Join-Path $modDst "COTL_MP_Steam.dll") -Force

    $coreDll = Join-Path $ModOutDir "COTL_MP_Steam.Core.dll"
    Copy-Item -LiteralPath $coreDll -Destination (Join-Path $modDst "COTL_MP_Steam.Core.dll") -Force

    if (Test-Path $ModAssetsDir) {
        $assetsDst = Join-Path $modDst "Assets"
        New-Item -ItemType Directory -Force -Path $assetsDst | Out-Null
        Copy-Item -Path (Join-Path $ModAssetsDir "*") -Destination $assetsDst -Recurse -Force
    }

    # Clean stale per-run logs
    $oldLogs = @(Get-ChildItem -LiteralPath $logsDir -File -Filter "*.jsonl")
    $oldLogs += @(Get-Item -LiteralPath (Join-Path $logsDir "chaos_stats.json"), (Join-Path $logsDir "chaos.stop") -ErrorAction SilentlyContinue)
    $oldLogs += @(Get-Item -LiteralPath (Join-Path $bepDir "LogOutput.log"), (Join-Path $logsDir "Player.log") -ErrorAction SilentlyContinue)
    if ($oldLogs.Count) {
        $archive = Join-Path $logsDir (Get-Date -Format 'yyyyMMdd_HHmmss_fff')
        New-Item -ItemType Directory -Path $archive | Out-Null
        foreach ($file in $oldLogs) { Move-Item -LiteralPath $file.FullName -Destination $archive }
    }

    # Optional seed saves for host
    if ($Role -eq "host" -and -not [string]::IsNullOrWhiteSpace($SaveFixtureDir)) {
        if (!(Test-Path -LiteralPath $SaveFixtureDir -PathType Container)) { throw "Save fixture directory not found." }
        Copy-Item -Path (Join-Path $SaveFixtureDir "*") -Destination (Join-Path $savesRoot "saves") -Recurse -Force
    }

    # Verify boot.config has no single-instance=
    $verifyBoot = Get-Content -LiteralPath (Join-Path $dataDir "boot.config") -Raw
    if ($verifyBoot -match "single-instance") {
        throw "Sandbox $Role boot.config still contains single-instance!"
    }

    return $instDir
}

function Audit-InstanceLogs {
    param([string]$Role, [string]$InstDir)
    $issues = @()
    $bepLog = Join-Path $InstDir "BepInEx\LogOutput.log"
    $playerLog = Join-Path $InstDir "logs\Player.log"
    $fontWarning = '^UnityEngine\.AddressableAssets\.InvalidKeyException: .*Key=Assets/Resources_moved/LaptureRegular\.asset$'
    $pLines = if (Test-Path $playerLog) { Get-Content -LiteralPath $playerLog }

    if (Test-Path $bepLog) {
        $lines = Get-Content -LiteralPath $bepLog
        foreach ($ln in $lines) {
            # BepInEx sometimes mirrors the exact Player.log warning. Report it once below.
            if ($ln -match '^\[Error\s*:\s*Unity Log\] (.+)$') {
                $message = $Matches[1]
                if ($message -match $fontWarning -and $pLines -ccontains $message) { continue }
            }
            if ($ln -match "Could not find method for type" -or $ln -match "NullReferenceException" -or $ln -match "\[Error\s*:") {
                $issues += "[$Role BepInEx] $ln"
            }
        }
    }
    else {
        $issues += "[$Role BepInEx] Missing LogOutput.log"
    }

    if (Test-Path $playerLog) {
        $nreCount = ($pLines | Select-String -SimpleMatch "NullReferenceException" | Measure-Object).Count
        if ($nreCount -gt 0) {
            $issues += "[$Role Player.log] Found $nreCount NullReferenceException occurrences"
        }
        foreach ($line in $pLines) {
            if ($line -match $fontWarning) {
                Write-Warning "[$Role Player.log] Missing vanilla font LaptureRegular.asset"
            } elseif ($line -match 'Player GotoAndStop Timed out|walk order from the host overran|^[\w.]+(Exception|Error):|^Exception:') {
                $issues += "[$Role Player.log] $line"
            }
        }
    } else {
        $issues += "[$Role Player.log] Missing Player.log"
    }
    return $issues
}

function Invoke-BridgeCommand {
    param([int]$Port, [string]$Command, [int]$TimeoutMs = 3000)
    $client = New-Object System.Net.Sockets.TcpClient
    try {
        $ar = $client.BeginConnect("127.0.0.1", $Port, $null, $null)
        if (-not $ar.AsyncWaitHandle.WaitOne($TimeoutMs, $false)) {
            return $null
        }
        $client.EndConnect($ar)
        $stream = $client.GetStream()
        $stream.ReadTimeout = $TimeoutMs
        $stream.WriteTimeout = $TimeoutMs
        $writer = New-Object System.IO.StreamWriter($stream, (New-Object System.Text.UTF8Encoding($false)))
        $writer.AutoFlush = $true
        $reader = New-Object System.IO.StreamReader($stream, [System.Text.Encoding]::UTF8)
        $writer.WriteLine($Command)
        $line = $reader.ReadLine()
    }
    catch {
        return $null
    }
    finally {
        $client.Close()
    }
    if (!$line) { return $null }
    $reply = ConvertFrom-Json -InputObject $line
    if ($reply.ok -ne $true) { throw "DevBridge $Port rejected $Command ($line)" }
    return $reply
}

function Test-FirstSnow {
    $initial = Invoke-BridgeCommand $HostBridgePort 'SNOW_SETUP' 8000
    $sent = $false
    $seen = $false
    $seenAt = $null
    $talk = $false
    $previous = ''
    while ((Get-Date) -lt $deadline) {
        Start-Sleep -Milliseconds 450
        $h = Invoke-BridgeCommand $HostBridgePort 'SNOW_PROBE'
        $g = Invoke-BridgeCommand $GuestBridgePort 'SNOW_PROBE'
        if (!$h -or !$g) { continue }
        $summary = "stage $($h.stage)/$($g.stage) mushrooms $($h.mushrooms)/$($g.mushrooms) snow $($h.snow)/$($g.snow) weather $($h.weather)($($h.strength))/$($g.weather)($($g.strength)) dialog $($h.talk)/$($g.talk) blocked $($h.blocked)/$($g.blocked) decor $($h.decor)/$($g.decor) state $($h.state)/$($g.state)"
        if ($summary -ne $previous) { Write-Output "[sandbox] $summary"; $previous = $summary }
        if (!$h.dlc -or !$g.dlc -or !$h.altar -or !$g.altar) { throw "Woolhaven shrine unavailable. Host $h guest $g" }
        if (!$sent -and $h.near -and $h.state -eq 'Idle' -and $g.mushrooms -eq $initial.mushrooms) {
            $null = Invoke-BridgeCommand $HostBridgePort 'SNOW_OFFER'
            $sent = $true
        }
        if ($g.talk) { $talk = $true }
        if ($g.weather -eq 'Snowing' -and $g.strength -eq 'Dusting' -and $g.snow -eq 1) {
            $seen = $true
            if (!$seenAt) { $seenAt = Get-Date }
        }
        if ($seen -and $g.weather -eq 'Snowing' -and $g.strength -ne 'Dusting') {
            throw "Guest snow strength corrupted after DayTimeSync: $($g.strength)"
        }
        if ($sent -and $h.stage -eq 1) {
            $null = Invoke-BridgeCommand $HostBridgePort 'SNOW_ADVANCE'
            $snowSettled = $seenAt -and ((Get-Date) - $seenAt).TotalSeconds -ge 2.0
            if ($seen -and $snowSettled -and $talk -and $h.snow -eq 1 -and $g.snow -eq 1 -and
                    $g.weather -eq 'Snowing' -and $g.strength -eq 'Dusting' -and !$h.blocked -and !$g.blocked -and
                    $g.stage -eq 1 -and $h.mushrooms -eq ($initial.mushrooms - 5) -and $h.mushrooms -eq $g.mushrooms -and
                    $h.decor -and $g.decor -and $g.state -eq 'Idle' -and $h.state -eq 'Idle') {
                Write-Output "[sandbox] First snow (Dusting), dialogue and decoration mirrored, both players released"
                return
            }
        }
    }
    throw "First snow timed out. $previous"
}

function Test-CoopActivities {
    $initial = Invoke-BridgeCommand $HostBridgePort 'COOP_STATUE' 8000
    $step = 'statue'
    $completeBy = $null
    $reelHoldUntil = $null
    $previous = ''
    while ((Get-Date) -lt $deadline) {
        Start-Sleep -Milliseconds 350
        $h = Invoke-BridgeCommand $HostBridgePort 'COOP_PROBE'
        $g = Invoke-BridgeCommand $GuestBridgePort 'COOP_PROBE'
        if (!$h -or !$g) { continue }
        $summary = "$step $($h.location)/$($g.location) stock $($h.stock)/$($g.stock) crystals $($h.crystals)/$($g.crystals) fishing $($g.fishing) lb=$($g.letterbox) fa=$($g.fishingActive) distance $([math]::Round($g.distance,1)) fish $($h.fish)/$($g.fish) total $($h.total)/$($g.total)"
        if ($summary -ne $previous) { Write-Output "[sandbox] $summary"; $previous = $summary }
        if ($step -eq 'reward' -and $g.fishing -eq 'Idle' -and !$completeBy) { $completeBy = (Get-Date).AddSeconds(10) }
        if ($completeBy -and (Get-Date) -gt $completeBy) { throw "Reward missing after a completed catch. $previous" }
        if ($step -eq 'statue' -and $g.full -and $g.stock -eq 1) {
            $null = Invoke-BridgeCommand $GuestBridgePort 'COOP_COLLECT'
            $step = 'collect'
        } elseif ($step -eq 'collect' -and $h.stock -eq 0 -and $g.stock -eq 0 -and !$h.full -and !$g.full -and
                  $h.crystals -eq ($initial.crystals + 3) -and $g.crystals -eq $h.crystals) {
            $null = Invoke-BridgeCommand $HostBridgePort 'COOP_SHORE'
            $step = 'shore'
            Start-Sleep -Seconds 5
        } elseif ($step -eq 'shore' -and $h.ready -and $g.ready -and $g.standing -and $h.standing) {
            $null = Invoke-BridgeCommand $GuestBridgePort 'COOP_WALK'
            $step = 'pier'
        } elseif ($step -eq 'pier' -and $g.distance -ge 0 -and $g.distance -le [math]::Max(2.5, [double]$g.activate + 0.5) -and $g.standing) {
            $null = Invoke-BridgeCommand $GuestBridgePort 'COOP_FISH'
            $step = 'cast'
        } elseif ($step -eq 'cast' -and $g.fishing -eq 'Aiming') {
            $null = Invoke-BridgeCommand $GuestBridgePort 'COOP_FISH'
            $step = 'hook'
        } elseif ($step -eq 'hook' -and $g.fishing -eq 'Reeling') {
            $null = Invoke-BridgeCommand $GuestBridgePort 'COOP_FISH'
            $step = 'reel'
        } elseif ($step -in 'hook','reel' -and $g.fishing -eq 'Attacking') {
            # Hold active reeling past CutsceneSync's 7s letterbox-autofree threshold to prove fishing is never aborted.
            if (!$reelHoldUntil) {
                $reelHoldUntil = (Get-Date).AddSeconds(8.5)
                $step = 'reelHold'
            }
        } elseif ($step -eq 'reelHold') {
            if ($g.fishing -ne 'Attacking' -or !$g.letterbox -or !$g.fishingActive -or $g.standing) {
                throw "Fishing interrupted during 8.5s reel hold! $summary"
            }
            if ((Get-Date) -lt $reelHoldUntil) {
                $null = Invoke-BridgeCommand $GuestBridgePort 'COOP_REEL_HOLD'
            } else {
                $null = Invoke-BridgeCommand $GuestBridgePort 'COOP_FISH'
                $step = 'reward'
            }
        } elseif ($step -eq 'reward' -and $g.fishing -eq 'Idle' -and $g.total -eq ($initial.total + 1) -and
                  $h.total -eq $g.total -and $h.fish -eq ($initial.fish + 2) -and $h.fish -eq $g.fish) {
            $hv = Invoke-BridgeCommand $HostBridgePort 'GET_STATE'
            $gv = Invoke-BridgeCommand $GuestBridgePort 'GET_STATE'
            if (!$hv -or !$gv -or (Get-PlanarDistance $hv.lpos $gv.rpos) -ge 0.25 -or
                    (Get-PlanarDistance $gv.lpos $hv.rpos) -ge 0.25) { throw 'Players disagree on final pier positions' }
            Write-Output "[sandbox] Statue and fishing (after 8.5s reel hold) paid exactly once. Both pier positions match within 0.25 units."
            return
        }
    }
    throw "Activity timed out at $previous"
}

function Get-PlanarDistance($A, $B) {
    $dx = $A[0] - $B[0]
    $dy = $A[1] - $B[1]
    return [Math]::Sqrt($dx * $dx + $dy * $dy)
}

function Start-SandboxGuest([string]$guestDir, [int]$GuestPort, [int]$GuestBridgePort, [int]$guestTargetPort) {
    $guestArgs = @(
        "-silent-crashes",
        "-noaudio",
        "-screen-fullscreen", "0",
        "-screen-width", "960",
        "-screen-height", "540",
        "-popupwindow",
        "-logFile", "`"$(Join-Path $guestDir 'logs\Player.log')`"",
        "--mp-transport=local",
        "--mp-role=guest",
        "--mp-bind=127.0.0.1:$GuestPort",
        "--mp-peer=127.0.0.1:$guestTargetPort",
        "--mp-save-dir=`"$(Join-Path $guestDir 'saves_root')`"",
        "--mp-skip-intro", $smallSandbox, $scriptedInput,
        "--mp-flight-recorder=`"$(Join-Path $guestDir 'logs')`"",
        "--mp-bridge-port=$GuestBridgePort"
    ) -join " "

    $proc = Start-Process -FilePath (Join-Path $guestDir "Cult Of The Lamb.exe") -WorkingDirectory $guestDir -ArgumentList $guestArgs -PassThru -WindowStyle Hidden
    $spawnedPids.Add($proc.Id)
    return $proc
}

function Test-PartyPositions($states, $location = 'Base') {
    for ($slot = 0; $slot -lt $states.Count; $slot++) {
        $player = $states[$slot]
        if (!$player -or !$player.connected -or !$player.main_local -or !$player.in_bounds -or
            $player.slot -ne $slot -or $player.players -ne $states.Count -or $player.trans -ne 'idle' -or
            $player.lstate -ne 'Idle' -or $player.loc -ne $location -or $player.epoch -ne $states[0].epoch) { return $false }
        foreach ($view in $states) {
            if (!$view -or !$view.party_pos[$slot] -or (Get-PlanarDistance $player.lpos $view.party_pos[$slot]) -ge 0.25) { return $false }
        }
    }
    return $true
}

function Invoke-PentagramProbe([int]$actor, [string]$action) {
    $port = $HostBridgePort + $actor
    $phase = 'opening'
    $since = Get-Date
    $stable = $null
    $state = $null
    Write-Output "[sandbox] Opening the world map on slot $actor for $action"
    if (!(Invoke-BridgeCommand $port 'PENTAGRAM_OPEN')) { throw "Cannot start teleporter" }
    while ((Get-Date) -lt $deadline) {
        Start-Sleep -Milliseconds 350
        $views = @()
        for ($i = 0; $i -lt $PartySize; $i++) {
            $view = Invoke-BridgeCommand ($HostBridgePort + $i) 'GET_STATE' 3000
            if (!$view -or !$view.isolated -or !$view.connected -or $view.epoch -ne $expectedEpoch) { throw "Lost isolated peer $i" }
            $views += $view
        }
        $state = $views[$actor]
        if (((Get-Date) - $since).TotalSeconds -gt 25) {
            throw "Pentagram $phase timed out for slot $actor, state=$($state.lstate), locked=$($state.state_locked), map=$($state.world_map), visible=$($state.visible), timescale=$($state.time_scale)"
        }
        if ($phase -eq 'opening') {
            if (!$state.world_map) { continue }
            $phase = 'map'
            $since = Get-Date
        } elseif ($phase -eq 'map') {
            if (!$state.world_map) { throw "World map closed before $action" }
            if (((Get-Date) - $since).TotalSeconds -lt 2) { continue }
            if (!(Invoke-BridgeCommand $port $action)) { throw "Cannot close world map" }
            $phase = 'return'
            $since = Get-Date
        } elseif ($state.world_map -or $state.state_locked -or !$state.visible -or !(Test-PartyPositions $views)) {
            $stable = $null
        } elseif (!$stable) {
            $stable = Get-Date
        } elseif (((Get-Date) - $stable).TotalSeconds -ge 1) {
            if ($phase -eq 'walk') {
                $walked = Get-PlanarDistance $state.lpos $before
                if ($walked -lt 0.75) { throw "Slot $actor failed to move after $action" }
                Write-Output "[sandbox] $action slot $actor returned visible and unlocked, walked $walked units. All $PartySize clients agree."
                return
            }
            $before = $state.lpos
            $step = if ($actor -eq 0) { -1.5 } else { 1.5 }
            $move = [string]::Format([cultureinfo]::InvariantCulture, 'MOVE_TO {0} {1}', ($before[0] + $step), $before[1])
            if (!(Invoke-BridgeCommand $port $move)) { throw "Cannot walk after return" }
            $phase = 'walk'
            $since = Get-Date
            $stable = $null
        }
    }
    throw "Timed out in pentagram check ($phase)"
}

$slotLock = $null
$spawnedPids = New-Object System.Collections.Generic.List[int]

try {
    if (-not (Test-Path (Join-Path $GameDir "Cult Of The Lamb.exe"))) {
        throw "Game executable not found under GameDir: $GameDir"
    }

    $partyDungeon = $Scenario -eq 'S12_PartyDungeon'
    $partyTest = $partyDungeon -or $Scenario -in 'S08_PartyJoin','S09_PentagramReturn'
    if ($partyDungeon -and $PartySize -lt 3) { throw 'S12 needs three or four players' }
    $scriptedInput = if (!$KeepRunning) { '--mp-scripted-input' } else { '' }
    $smallSandbox = if ($partyDungeon -or ($partyTest -and $PartySize -eq 4) -or $Scenario -in 'S10_CoopActivities','S11_FirstSnow') { '--mp-small-sandbox' } else { '' }
    if ($Scenario -in 'S10_CoopActivities','S11_FirstSnow' -and ($SaveFixtureDir -or $KeepRunning)) { throw "This test requires a disposable scripted world" }
    if ($Scenario -eq 'S09_PentagramReturn' -and $SaveFixtureDir) { throw "S09 requires a disposable quick-start world" }
    if ($partyTest -and $Chaos) { throw "The UDP chaos proxy supports only one guest." }
    Acquire-SlotLock

    $modOutDir = Join-Path $RepoDir "src\COTL_MP_Steam\bin\$BuildConfig\netstandard2.1"
    $modAssetsDir = Join-Path $RepoDir "backup\COTL_MP_Steam_orig\Assets"
    if (-not (Test-Path $modAssetsDir)) {
        $modAssetsDir = Join-Path $RepoDir "COTL_MP_Steam\Assets"
    }

    Write-Output "[sandbox] Preparing isolated host and guest sandboxes under $SandboxRoot ..."
    $hostDir = Prepare-SandboxInstance -Role "host" -ModOutDir $modOutDir -ModAssetsDir $modAssetsDir
    $guestDir = Prepare-SandboxInstance -Role "guest" -ModOutDir $modOutDir -ModAssetsDir $modAssetsDir

    $extraDirs = @{}
    $extraProcs = @{}
    if ($partyTest) {
        for ($slot = 2; $slot -lt $PartySize; $slot++) {
            $extraDirs[$slot] = Prepare-SandboxInstance -Role "guest$slot" -ModOutDir $modOutDir -ModAssetsDir $modAssetsDir
        }
    }
    Write-Output "[sandbox] Verified host=$hostDir guest=$guestDir (single-instance stripped, saves isolated, Steam install untouched)"

    if ($PrepareOnly) {
        Write-Output "RESULT: PASS (SANDBOX READY - PrepareOnly)"
        exit 0
    }

    # Optional Layer 2 UDP chaos proxy
    $hostTargetPort = $GuestPort
    $guestTargetPort = $HostPort
    if ($Chaos) {
        $hostTargetPort = $ProxyHostPort
        $guestTargetPort = $ProxyGuestPort
        $proxyScript = Join-Path $RepoDir "tools\udp_chaos_proxy.py"
        $proxyStats = Join-Path $hostDir "logs\chaos_stats.json"
        $proxyStop = Join-Path $hostDir "logs\chaos.stop"
        $proxyArgs = @(
            "-I", "`"$proxyScript`"",
            "--host-port", $HostPort,
            "--guest-port", $GuestPort,
            "--proxy-host-port", $ProxyHostPort,
            "--proxy-guest-port", $ProxyGuestPort,
            "--rtt-ms", $RttMs,
            "--jitter-ms", $JitterMs,
            "--loss-pct", $LossPct,
            "--reorder-pct", $ReorderPct,
            "--dup-pct", $DupPct,
            "--seed", $Seed,
            "--stop-file", "`"$proxyStop`"",
            "--stats-file", "`"$proxyStats`""
        ) -join " "
        $proxyProc = Start-Process -FilePath "python" -ArgumentList $proxyArgs -PassThru -WindowStyle Hidden
        $spawnedPids.Add($proxyProc.Id)
        Write-Output "[sandbox] Started udp_chaos_proxy.py (PID $($proxyProc.Id), RTT=${RttMs}ms, loss=${LossPct}%)"
        Start-Sleep -Milliseconds 300
        if ($proxyProc.HasExited) { throw "UDP proxy failed to start" }
    }

    $hostArgs = @(
        "-silent-crashes",
        "-noaudio",
        "-screen-fullscreen", "0",
        "-screen-width", "960",
        "-screen-height", "540",
        "-popupwindow",
        "-logFile", "`"$(Join-Path $hostDir 'logs\Player.log')`"",
        "--mp-transport=local",
        "--mp-role=host",
        "--mp-bind=127.0.0.1:$HostPort",
        "--mp-peer=127.0.0.1:$hostTargetPort",
        "--mp-save-dir=`"$(Join-Path $hostDir 'saves_root')`"",
        "--mp-skip-intro", $smallSandbox, $scriptedInput,
        "--mp-flight-recorder=`"$(Join-Path $hostDir 'logs')`"",
        "--mp-bridge-port=$HostBridgePort"
    ) -join " "

    $hostProc = Start-Process -FilePath (Join-Path $hostDir "Cult Of The Lamb.exe") -WorkingDirectory $hostDir -ArgumentList $hostArgs -PassThru -WindowStyle Hidden
    $spawnedPids.Add($hostProc.Id)
    Write-Output "[sandbox] Launched Host PID=$($hostProc.Id)"

    Start-Sleep -Seconds 2

    $guestProc = Start-SandboxGuest $guestDir $GuestPort $GuestBridgePort $guestTargetPort
    Write-Output "[sandbox] Launched Guest PID=$($guestProc.Id)"

    # Poll DevBridge readiness & crash detection until timeout
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    $portalChecked = $false
    $stage = "menus"
    $stableSince = $null
    $lastStatus = ""
    $destination = "Base"
    $crusade = $partyDungeon -or $Scenario -in "S03_DungeonEntry","S04_Revive","S05_CultReturn","S07_EnemyVisibility"
    $expectedEpoch = 1
    $faults = @('HIDE_GUEST_BODY','RECYCLE_GUEST_ENEMY')
    $faultIndex = 0
    $failedReason = ""

    while ((Get-Date) -lt $deadline) {
        if ($hostProc.HasExited) {
            $failedReason = "Host process exited early with code $($hostProc.ExitCode)"
            break
        }
        if ($guestProc.HasExited) {
            $failedReason = "Guest process exited early with code $($guestProc.ExitCode)"
            break
        }

        $h = Invoke-BridgeCommand $HostBridgePort "GET_STATE" 1000
        $g = Invoke-BridgeCommand $GuestBridgePort "GET_STATE" 1000
        if (!$h -or !$g) { $stableSince = $null; Start-Sleep -Milliseconds 500; continue }
        if (!$h.isolated -or !$g.isolated) { throw "Sandbox save isolation failed" }
        $status = "$stage host=$($h.scene)/$($h.loc)/$($h.role)/$($h.players)/$($h.epoch) guest=$($g.scene)/$($g.loc)/$($g.role)/$($g.players)/$($g.epoch)"
        if ($status -ne $lastStatus) { Write-Output "[sandbox] $status"; $lastStatus = $status }
        if ($stage -eq "menus" -and $h.scene -eq "Main Menu" -and $g.scene -eq "Main Menu" -and
            $h.trans -eq "idle" -and $g.trans -eq "idle") {
            if ($Scenario -eq "S00_MainMenu") { $stage = "passed" }
            else {
                $command = if ($SaveFixtureDir) { "LOAD_SAVE $SaveSlot" } else { "NEW_BASE $SaveSlot" }
                if (!$SaveFixtureDir -and $crusade) { $command += " Dungeon1" }
                if (!(Invoke-BridgeCommand $HostBridgePort $command 8000)) { throw "No response to $command" }
                $stage = "loading"
            }
        }
        elseif ($stage -eq "loading" -and $h.playable -and $h.scene -eq "Base Biome 1" -and $h.trans -eq "idle" -and
            $h.loc -eq 'Base' -and $h.lstate -eq 'Idle') {
            if (!(Invoke-BridgeCommand $HostBridgePort "HOST_LOCAL")) { throw "Local hosting failed" }
            if (!(Invoke-BridgeCommand $GuestBridgePort "JOIN_LOCAL")) { throw "Local join failed" }
            $stage = "sync"
        }
        elseif ($stage -in 'nextGuest','joinParty','party','partyWalk','partyDoors','partyDungeon','partyRoom') {
            if ($stage -eq 'nextGuest') {
                $slot = 2 + $extraProcs.Count
                $port = $GuestBridgePort + $slot - 1
                $extraProcs[$slot] = Start-SandboxGuest $extraDirs[$slot] ($ProxyGuestPort + $slot - 1) $port $HostPort
                Write-Output "[sandbox] Launched guest$slot PID=$($extraProcs[$slot].Id)"
                $stage = 'joinParty'
            }
            $states = @($h, $g)
            for ($i = 2; $i -le $slot; $i++) {
                if ($extraProcs[$i].HasExited) { throw "Guest $i exited early" }
                $view = Invoke-BridgeCommand ($GuestBridgePort + $i - 1) 'GET_STATE' 1000
                if ($view -and !$view.isolated) { throw "Guest $i save isolation failed" }
                $states += $view
            }
            $last = $states[$slot]
            if ($stage -eq 'joinParty') {
                if ($last -and $last.scene -eq 'Main Menu' -and $last.trans -eq 'idle') {
                    if (!(Invoke-BridgeCommand $port 'JOIN_LOCAL')) { throw "Guest $slot join failed" }
                    $stage = 'party'
                }
            } elseif ($stage -in 'partyDoors','partyDungeon','partyRoom') {
                $ready = $h.epoch -ge $expectedEpoch -and (Test-PartyPositions $states $h.loc)
                $mask = (1 -shl $PartySize) - 1
                if ($ready -and $stage -eq 'partyDungeon' -and
                    (Get-PlanarDistance $states[1].lpos $states[2].lpos) -lt 0.45) { $ready = $false }
                foreach ($view in $states) {
                    if (!$view -or !$view.visible -or $view.state_locked -or
                        $view.arrival_wait -or $view.party_visible -ne $mask -or $view.party_tagged -ne $mask -or
                        ($stage -eq 'partyDoors' -and $view.loc -ne 'DoorRoom') -or
                        ($stage -ne 'partyDoors' -and ($view.scene -ne 'Dungeon1' -or $view.rx -ne $h.rx -or $view.ry -ne $h.ry))) { $ready = $false }
                }
                if (!$ready) { $stableSince = $null }
                elseif (!$stableSince) { $stableSince = Get-Date }
                elseif (((Get-Date) - $stableSince).TotalSeconds -ge 2) {
                    $stableSince = $null
                    $expectedEpoch = $h.epoch + 1
                    if ($stage -eq 'partyDoors') {
                        if (!(Invoke-BridgeCommand $HostBridgePort 'USE_DOOR Dungeon1')) { throw 'Dungeon entry failed' }
                        $stage = 'partyDungeon'
                    } elseif ($stage -eq 'partyDungeon') {
                        $previousRoom = "$($h.rx),$($h.ry)"
                        if (!(Invoke-BridgeCommand $HostBridgePort 'USE_DOOR NextRoom')) { throw 'Room transition failed' }
                        $stage = 'partyRoom'
                    } else {
                        if ("$($h.rx),$($h.ry)" -eq $previousRoom) { throw 'Room did not change' }
                        $stage = 'passed'
                    }
                }
            } elseif (!(Test-PartyPositions $states)) {
                $stableSince = $null
            } elseif (!$stableSince) {
                $stableSince = Get-Date
            } elseif (((Get-Date) - $stableSince).TotalSeconds -ge 2) {
                $stableSince = $null
                if ($stage -eq 'party') {
                    $origin = $last.lpos
                    # Give the third guest its own destination so two swapped puppets cannot pass.
                    $x = if ($slot -eq 3) { $origin[0] } else { $origin[0] - 1.5 }
                    $y = if ($slot -eq 3) { $origin[1] - 1.5 } else { $origin[1] }
                    $move = [string]::Format([cultureinfo]::InvariantCulture, 'MOVE_TO {0} {1}', $x, $y)
                    if (!(Invoke-BridgeCommand $port $move)) { throw "Guest $slot move failed" }
                    $stage = 'partyWalk'
                } else {
                    $distance = Get-PlanarDistance $last.lpos $origin
                    if ($distance -lt 0.75) { throw "Guest $slot did not move ($distance)" }
                    Write-Output "[sandbox] Guest $slot walked $distance units. All $($states.Count) clients agree on every slot within 0.25."
                    $stage = if ($states.Count -eq $PartySize) { 'passed' } else { 'nextGuest' }
                    if ($stage -eq 'passed' -and $partyDungeon) {
                        $expectedEpoch = $h.epoch + 1
                        if (!(Invoke-BridgeCommand $HostBridgePort 'USE_DOOR DoorRoom')) { throw 'Door failed' }
                        $stage = 'partyDoors'
                    }
                }
            }
        }
        elseif ($stage -eq 'balance' -and $g.points -eq 2 -and $g.stones -eq 1 -and $g.pieces -eq 2) {
            $probe = Invoke-BridgeCommand $GuestBridgePort 'CULT_PROBE'
            if (!$probe) { throw "Cult purchase probe failed" }
            Write-Output "[sandbox] Guest requested $($probe.upgrade) twice"
            $stage = 'purchase'
        }
        elseif ($stage -eq 'purchase' -and $h.points -eq 1 -and $g.points -eq 1 -and
            $g.last_upgrade -eq $probe.upgrade -and $h.last_upgrade -eq $probe.upgrade -and $h.last_unlocked -and $g.last_unlocked) {
            if (!(Invoke-BridgeCommand $HostBridgePort 'USE_DOOR DoorRoom')) { throw "Host door failed" }
            $destination = "DoorRoom"
            $expectedEpoch++
            $stage = 'enter'
        }
        elseif ($stage -in "sync","walk","enter","exit","returned") {
            if ($h.connected -and $g.connected -and $h.role -eq "host" -and $g.role -eq "guest" -and
                $h.scene -eq "Base Biome 1" -and $g.scene -eq $h.scene -and $h.loc -eq $destination -and $g.loc -eq $h.loc -and
                $h.epoch -eq $expectedEpoch -and $h.epoch -eq $g.epoch -and $h.trans -eq "idle" -and $g.trans -eq "idle" -and
                $h.coop -and $g.coop -and $h.players -eq 2 -and $g.players -eq 2 -and
                $h.main_local -and $g.main_local -and $h.in_bounds -and $g.in_bounds -and
                $h.lstate -eq 'Idle' -and $g.lstate -eq 'Idle' -and
                (Get-PlanarDistance $h.lpos $g.rpos) -lt 0.25 -and (Get-PlanarDistance $g.lpos $h.rpos) -lt 0.25 -and
                $h.local_lamb -eq $true -and $g.local_lamb -eq $false -and
                $h.remote_lamb -eq $false -and $g.remote_lamb -eq $true) {
                if (!$stableSince) { $stableSince = Get-Date }
                if (((Get-Date) - $stableSince).TotalSeconds -ge 3) {
                    $stableSince = $null
                    if ($stage -eq "sync") {
                        $origin = $g.lpos
                        $move = [string]::Format([cultureinfo]::InvariantCulture, 'MOVE_TO {0} {1}', ($origin[0] + 1.5), $origin[1])
                        if (!(Invoke-BridgeCommand $GuestBridgePort $move 8000)) { throw "Guest move failed" }
                        $stage = "walk"
                    } elseif ($stage -eq "walk") {
                        $distance = Get-PlanarDistance $g.lpos $origin
                        if ($distance -lt 0.75) { throw "Guest did not move ($distance)" }
                        Write-Output "[sandbox] Guest walked $distance units, both peers agree on both positions within 0.25 units"
                        if ($partyTest) {
                            $stage = if ($PartySize -gt 2) { 'nextGuest' } else { 'passed' }
                        } elseif ($Scenario -in 'S10_CoopActivities','S11_FirstSnow') {
                            if ($Scenario -eq 'S11_FirstSnow') { Test-FirstSnow } else { Test-CoopActivities }
                            $stage = 'passed'
                        } elseif ($Scenario -eq 'S06_BaseResources') {
                            $fixture = Invoke-BridgeCommand $HostBridgePort 'BASE_FIXTURE' 8000
                            $ids = "$($fixture.id) $($fixture.follower)"
                            $stage = 'station'
                        } elseif ($Scenario -eq 'S05_CultReturn') {
                            if (!(Invoke-BridgeCommand $HostBridgePort 'CULT_PROBE')) { throw "Cult fixture failed" }
                            $stage = 'balance'
                        } elseif ($Scenario -eq "S02_BaseDoors" -or $crusade) {
                            if (!(Invoke-BridgeCommand $HostBridgePort 'USE_DOOR DoorRoom')) { throw "Host door failed" }
                            $destination = "DoorRoom"
                            $expectedEpoch++
                            $stage = "enter"
                        } else { $stage = "passed" }
                    } elseif ($stage -eq "enter" -and $crusade) {
                        if (!(Invoke-BridgeCommand $HostBridgePort 'USE_DOOR Dungeon1')) { throw "Dungeon entry failed" }
                        $expectedEpoch++
                        $stage = "dungeon"
                    } elseif ($stage -eq "enter") {
                        if (!(Invoke-BridgeCommand $GuestBridgePort 'USE_DOOR Base')) { throw "Guest door failed" }
                        $destination = "Base"
                        $expectedEpoch++
                        $stage = "exit"
                    } elseif ($stage -eq 'returned') {
                        foreach ($peer in $h,$g) {
                            if ($peer.points -ne 1 -or $peer.stones -ne 1 -or $peer.pieces -ne 2 -or
                                !$peer.last_unlocked -or $peer.last_upgrade -ne $probe.upgrade) { throw 'Cult progress diverged after return' }
                        }
                        Write-Output "[sandbox] Shared progress intact on return, one purchase charged"
                        $stage = 'passed'
                    } else { $stage = "passed" }
                }
            } else { $stableSince = $null }
        }
        elseif ($stage -in 'station','collect','bless','romance') {
            $hs = Invoke-BridgeCommand $HostBridgePort "BASE_STATUS $ids"
            $gs = Invoke-BridgeCommand $GuestBridgePort "BASE_STATUS $ids"
            if (!$hs -or !$gs) { continue }
            if ($stage -eq 'station' -and $gs.stacks -eq 7 -and $gs.npc -and $hs.weeds -gt 0 -and $gs.weeds -eq $hs.weeds) {
                Write-Output "[sandbox] Matched station and follower IDs, $($gs.weeds) weeds on each peer"
                $null = Invoke-BridgeCommand $GuestBridgePort "BASE_TAKE $ids"
                $stage = 'collect'
            } elseif ($stage -eq 'collect' -and $hs.stacks -gt 0 -and $gs.stacks -eq $hs.stacks -and $hs.logs -eq $gs.logs) {
                if ($hs.logs + $hs.stacks -ne $fixture.logs + 7) { throw 'Chest stock and payout diverged' }
                $null = Invoke-BridgeCommand $GuestBridgePort "BASE_TAKE $ids"
            } elseif ($stage -eq 'collect' -and $hs.stacks -eq 0 -and $gs.stacks -eq 0 -and $hs.logs -eq ($fixture.logs + 7) -and $gs.logs -eq $hs.logs) {
                Write-Output "[sandbox] Repeated guest interactions paid exactly seven logs. Retrying empty chest."
                $null = Invoke-BridgeCommand $GuestBridgePort "BASE_TAKE $ids"
                $null = Invoke-BridgeCommand $GuestBridgePort "BASE_BLESS $ids"
                $stage = 'bless'
                $sinceBless = Get-Date
            } elseif ($stage -in 'bless','romance') {
                if ($hs.wheel -or $gs.wheel -or $h.lstate -eq 'InActive' -or $g.lstate -eq 'InActive') { throw 'Unexpected follower interaction' }
                if ($hs.logs -ne ($fixture.logs + 7) -or $gs.logs -ne $hs.logs) { throw 'Chest payout changed' }
                if ($stage -eq 'bless' -and $hs.blessed -and $gs.blessed -and ((Get-Date) - $sinceBless).TotalSeconds -gt 9 -and (Get-PlanarDistance $hs.pos $gs.pos) -lt 0.75) {
                    Write-Output "[sandbox] Bless confirmed, follower positions agree, no wheel or duplicate payout"
                    $null = Invoke-BridgeCommand $GuestBridgePort "BASE_ROMANCE $ids"
                    $stage = 'romance'
                    $sinceRomance = Get-Date
                } elseif ($stage -eq 'romance' -and $hs.kisses -eq 1 -and $gs.kisses -eq 1 -and
                    ((Get-Date) - $sinceRomance).TotalSeconds -gt 10 -and (Get-PlanarDistance $hs.pos $gs.pos) -lt 0.75) {
                    Write-Output "[sandbox] One completed Romance on both peers, no wheel or duplicate payout"
                    $stage = 'passed'
                }
            }
        }
        elseif ($stage -eq 'visibility') {
            if ($h.enemies -gt 0 -and $h.enemies -eq $g.enemies -and $h.visible_enemies -gt 0 -and $g.visible_enemies -eq $h.visible_enemies) {
                if (!$stableSince) { $stableSince = Get-Date }
                if ($faultIndex -lt $faults.Count -and ((Get-Date) - $stableSince).TotalSeconds -ge 1) {
                    $fault = Invoke-BridgeCommand $GuestBridgePort $faults[$faultIndex]
                    if (!$fault -or !$fault.ok) { throw "No visible regular enemy to test" }
                    Write-Output "[sandbox] $($faults[$faultIndex]) id=$($fault.id), remaining bodies=$($fault.visible)"
                    $faultIndex++
                    $stableSince = $null
                } elseif (((Get-Date) - $stableSince).TotalSeconds -ge 8) {
                    Write-Output "[sandbox] Enemy counts and rendered bodies match for 8 seconds ($($g.visible_enemies) visible)"
                    $stage = 'passed'
                }
            } else { $stableSince = $null }
        }
        elseif ($stage -in 'dungeon','room') {
            if ($h.connected -and $g.connected -and $h.coop -and $g.coop -and $h.players -eq 2 -and $g.players -eq 2 -and
                $h.scene -eq 'Dungeon1' -and $g.scene -eq $h.scene -and $h.loc -eq $g.loc -and
                $h.main_local -and $g.main_local -and $h.in_bounds -and $g.in_bounds -and
                $h.trans -eq 'idle' -and $g.trans -eq 'idle' -and $h.epoch -ge $expectedEpoch -and
                $h.epoch -eq $g.epoch -and $h.rx -eq $g.rx -and $h.ry -eq $g.ry -and
                $h.lstate -eq 'Idle' -and $g.lstate -eq 'Idle' -and
                (Get-PlanarDistance $h.lpos $g.rpos) -lt 0.25 -and (Get-PlanarDistance $g.lpos $h.rpos) -lt 0.25) {
                if (!$stableSince) { $stableSince = Get-Date }
                if (((Get-Date) - $stableSince).TotalSeconds -ge 2) {
                    $stableSince = $null
                    Write-Output "[sandbox] Both players in room $($h.rx),$($h.ry) epoch $($h.epoch)"
                    if ($stage -eq 'dungeon' -and $Scenario -eq 'S04_Revive') {
                        # Let both room-entry wake routines finish before testing a manual revive.
                        $stage = "waitForKnockout"
                        $stableSince = Get-Date
                    } elseif ($stage -eq 'dungeon' -and $Scenario -eq 'S05_CultReturn') {
                        if (!(Invoke-BridgeCommand $HostBridgePort 'RETURN_BASE')) { throw "Return failed" }
                        $expectedEpoch = $h.epoch + 1
                        $destination = 'Base'
                        $stage = 'returned'
                    } elseif ($stage -eq 'dungeon') {
                        if ($Scenario -eq 'S07_EnemyVisibility') {
                            $null = Invoke-BridgeCommand $HostBridgePort 'DUNGEON_PROBE'
                            $null = Invoke-BridgeCommand $GuestBridgePort 'DUNGEON_PROBE'
                        }
                        $previousRoom = "$($h.rx),$($h.ry)"
                        $next = Invoke-BridgeCommand $HostBridgePort 'USE_DOOR NextRoom'
                        if (!$next) { throw "Room transition failed" }
                        $expectedEpoch = $h.epoch + 1
                        $stage = "room"
                    } else {
                        if ("$($h.rx),$($h.ry)" -eq $previousRoom) { throw "Room coordinates did not change" }
                        $stage = if ($Scenario -eq 'S07_EnemyVisibility') { 'visibility' } else { 'passed' }
                        if ($stage -eq 'visibility') {
                            (Invoke-BridgeCommand $HostBridgePort 'DUNGEON_PROBE').models | Format-Table
                            (Invoke-BridgeCommand $GuestBridgePort 'DUNGEON_PROBE').models | Format-Table
                        }
                        $stableSince = $null
                    }
                }
            } else { $stableSince = $null }
        }
        elseif ($stage -eq 'waitForKnockout' -and ((Get-Date) - $stableSince).TotalSeconds -ge 6) {
            $knockout = Invoke-BridgeCommand $HostBridgePort 'KNOCKOUT_GUEST'
            if (!$knockout) { throw "Knockout failed" }
            if ($knockout.knockedOut) {
                $hostHealth = $h.lhp
                $stableSince = $null
                $stage = "knockout"
            }
        }
        elseif ($stage -eq 'knockout') {
            if ($h.rev_gen[1] -or $g.rev_gen[1]) { throw "Unexpected auto-revive before interaction" }
            if (!$h.ko[1] -or !$g.ko[1] -or $h.rhp -ne 0 -or $g.lhp -ne 0) {
                $stableSince = $null
            }
            elseif (!$stableSince) {
                $stableSince = Get-Date
            } elseif (((Get-Date) - $stableSince).TotalSeconds -ge 1.5) {
                $revive = Invoke-BridgeCommand $HostBridgePort 'REVIVE_GUEST'
                if (!$revive -or $revive.cost -le 0) { throw "Revive failed" }
                $stableSince = $null
                $stage = 'revive'
            }
        }
        elseif ($stage -eq 'revive') {
            if ($h.rev_gen[1] -gt 1 -or $g.rev_gen[1] -gt 1) { throw "Duplicate revive" }
            if (!$h.ko[1] -and !$g.ko[1] -and $h.rev_gen[1] -eq 1 -and $g.rev_gen[1] -eq 1 -and
                $g.lhp -eq $revive.cost -and $g.lhp -eq $h.rhp -and $h.lhp -eq ($hostHealth - $revive.cost) -and $h.lhp -eq $g.rhp -and
                $h.lstate -eq 'Idle' -and $g.lstate -eq 'Idle' -and $h.connected -and $g.connected) {
                if (!$stableSince) { $stableSince = Get-Date }
                if (((Get-Date) - $stableSince).TotalSeconds -ge 4) {
                    Write-Output "[sandbox] Guest revived once. Host HP=$($h.lhp), guest HP=$($g.lhp)"
                    $stage = 'passed'
                }
            } else { $stableSince = $null }
        }
        if ($stage -eq "passed" -and $Scenario -eq 'S09_PentagramReturn' -and !$portalChecked) {
            Invoke-PentagramProbe 0 'PENTAGRAM_HIDE'
            Invoke-PentagramProbe 0 'PENTAGRAM_CANCEL'
            Invoke-PentagramProbe ($PartySize - 1) 'PENTAGRAM_HIDE'
            $portalChecked = $true
        }
        if ($stage -eq "passed" -and !$KeepRunning) { break }
        Start-Sleep -Milliseconds 500
    }

    if (-not $failedReason -and $stage -ne "passed") {
        $failedReason = "Timed out after ${TimeoutSeconds}s in $stage ($lastStatus)"
    }

    if ($Chaos) {
        # Stop-Process cannot deliver SIGTERM to Python on Windows. Give it time to save counters.
        New-Item -ItemType File -Path $proxyStop | Out-Null
        if (!$proxyProc.WaitForExit(4000) -or $proxyProc.ExitCode -ne 0) { throw "UDP proxy failed to finish" }
        [void]$spawnedPids.Remove($proxyProc.Id)
        $stats = Get-Content -LiteralPath $proxyStats -Raw | ConvertFrom-Json
        Write-Output "[sandbox] UDP host->guest=$($stats.host_to_guest_rx) guest->host=$($stats.guest_to_host_rx) dropped=$($stats.dropped) reordered=$($stats.reordered) duplicated=$($stats.duplicated)"
        if (!$failedReason -and $Scenario -ne "S00_MainMenu" -and (!$stats.host_to_guest_tx -or !$stats.guest_to_host_tx)) {
            throw "Missing bidirectional proxy traffic"
        }
    }
    # Cleanly terminate ONLY our spawned PIDs before log/trace inspection
    foreach ($pidToStop in $spawnedPids) {
        $proc = Get-Process -Id $pidToStop -ErrorAction SilentlyContinue
        if ($proc -and -not $proc.HasExited) {
            Stop-Process -Id $pidToStop -Force -ErrorAction SilentlyContinue
        }
    }
    $spawnedPids.Clear()
    Start-Sleep -Milliseconds 500

    # Audit logs for exceptions / broken patches
    $logIssues = @(Audit-InstanceLogs -Role "host" -InstDir $hostDir)
    $logIssues += @(Audit-InstanceLogs -Role "guest" -InstDir $guestDir)

    if ($partyTest -and !$failedReason) {
        foreach ($slot in $extraDirs.Keys) {
            $logIssues += @(Audit-InstanceLogs -Role "guest$slot" -InstDir $extraDirs[$slot])
        }
        foreach ($dir in (@($guestDir) + @($extraDirs.Values))) {
            $log = Join-Path $dir "BepInEx\LogOutput.log"
            if (!(Test-Path -LiteralPath $log)) { continue } # Reported by Audit-InstanceLogs.
            $loads = @(Select-String -LiteralPath $log -Pattern 'save received .*; entering ')
            if ($loads.Count -ne 1) { $logIssues += "Expected exactly one initial save in $dir, found $($loads.Count)" }
            $spawns = @(Select-String -LiteralPath $log -SimpleMatch 'spawning remote guest puppet as local slot')
            if ($spawns.Count -lt ($PartySize - 2) -or (!$partyDungeon -and $spawns.Count -ne ($PartySize - 2))) { $logIssues += "Unexpected number of guest puppet spawns in $dir ($($spawns.Count))" }
        }
    }

    # Run flight_diff.py if both traces were produced
    $hostTrace = Get-ChildItem -LiteralPath (Join-Path $hostDir "logs") -Filter "flight_*.jsonl" -ErrorAction SilentlyContinue | Sort-Object LastWriteTime -Descending | Select-Object -First 1
    $guestTrace = Get-ChildItem -LiteralPath (Join-Path $guestDir "logs") -Filter "flight_*.jsonl" -ErrorAction SilentlyContinue | Sort-Object LastWriteTime -Descending | Select-Object -First 1
    $flightRc = 0
    if (!$failedReason -and $Scenario -ne "S00_MainMenu") {
        if (!$hostTrace -or !$guestTrace) { throw "Missing flight traces for $Scenario" }
        if ($Scenario -eq "S04_Revive") {
            $sent = @(Select-String -LiteralPath $hostTrace.FullName -Pattern '"ev"\s*:\s*"revive_sent"')
            $received = @(Select-String -LiteralPath $guestTrace.FullName -Pattern '"ev"\s*:\s*"revive_recv"')
            if ($sent.Count -ne 1 -or $received.Count -ne 1) { throw "Expected exactly one revive on each peer" }
        }
        $flightScript = Join-Path $RepoDir "tools\flight_diff.py"
        $fixtureOut = Join-Path $SandboxRoot "last_divergence_fixture.json"
        & python -I $flightScript $hostTrace.FullName $guestTrace.FullName --out-fixture $fixtureOut
        $flightRc = $LASTEXITCODE
    }

    if (-not [string]::IsNullOrEmpty($failedReason)) {
        Write-Output "RESULT: FAIL ($failedReason)"
        exit 1
    }
    if ($logIssues.Count -gt 0) {
        Write-Output "[sandbox] Log issues detected:"
        $logIssues | Select-Object -First 20 | ForEach-Object { Write-Output "  $_" }
        Write-Output "RESULT: FAIL ($($logIssues.Count) log errors/exceptions)"
        exit 1
    }
    if ($flightRc -ne 0) {
        Write-Output "RESULT: FAIL (flight_diff reported sync divergence)"
        exit 1
    }

    Write-Output "RESULT: PASS ($Scenario)"
    exit 0
}
finally {
    foreach ($pidToStop in $spawnedPids) {
        $proc = Get-Process -Id $pidToStop -ErrorAction SilentlyContinue
        if ($proc -and -not $proc.HasExited) {
            Stop-Process -Id $pidToStop -Force -ErrorAction SilentlyContinue
        }
    }
    Release-SlotLock
}
