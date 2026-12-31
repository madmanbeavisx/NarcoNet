# A game folder of its own in the temp directory, so that nothing in the SPT install is written to.
$ErrorActionPreference = 'Stop'
$repo = Split-Path (Split-Path $PSScriptRoot)
$maps = 'com.mpstark.dynamicmaps.cfg'
if (Get-Process EscapeFromTarkov -ErrorAction SilentlyContinue) { throw 'The game is running already. Close it first.' }

function New-GameFolder([string]$SptPath, [string]$Root) {
    $bep = "$Root\BepInEx"
    New-Item -ItemType Directory "$bep\plugins\MadManBeavis-NarcoNet", "$bep\patchers\MadManBeavis-NarcoNet", "$bep\config", "$Root\NarcoNet_Data" | Out-Null
    foreach ($file in 'EscapeFromTarkov.exe', 'GameAssembly.dll', 'UnityPlayer.dll', 'baselib.dll', 'dstorage.dll', 'dstoragecore.dll', 'version.dll', 'winhttp.dll', 'doorstop_config.ini') {
        Copy-Item "$SptPath\$file" $Root
    }
    foreach ($folder in 'EscapeFromTarkov_Data', 'D3D12', 'dotnet') { # Only read by the game.
        if (Test-Path "$SptPath\$folder") { New-Item -ItemType Junction "$Root\$folder" -Target "$SptPath\$folder" | Out-Null }
    }
    foreach ($part in 'core', 'interop', 'unity-libs', 'cache', 'patchers\sptushonka-prepatch.dll', 'plugins\sptushonka', 'plugins\mpstark-dynamicmaps') {
        if (Test-Path "$SptPath\BepInEx\$part") { Copy-Item "$SptPath\BepInEx\$part" "$bep\$part" -Recurse }
    }
    "[General]`nPlugin collapsed default = false" | Set-Content "$bep\config\com.bepis.bepinex.configurationmanager.cfg"
    "[2. Dynamic Markers]`nShow Boss Markers = true`n`n[5. Mini-map]`nMini-map position = TopRight" | Set-Content "$bep\config\$maps"
    Copy-Item "$repo\NarcoNet.Patcher\bin\Release\NarcoNet.Patcher.dll" "$bep\patchers\MadManBeavis-NarcoNet"
    Copy-Item "$repo\tests\game\probe\bin\Release\NarcoNet.Probe.dll" "$bep\plugins"
    foreach ($part in 'NarcoNet', 'NarcoNet.UI', 'NarcoNet.Utilities') {
        Copy-Item "$repo\$part\bin\Release\$part.dll" "$bep\plugins\MadManBeavis-NarcoNet"
    }
}

# Links first: nothing may be deleted through them.
function Remove-GameFolder([string]$Root) {
    Get-ChildItem $Root -Directory | Where-Object LinkType | ForEach-Object { [IO.Directory]::Delete($_.FullName) }
    Remove-Item $Root -Recurse -Force
}

# Starts the game and returns its log once it holds the line, or the game has ended or takes too long.
function Invoke-Game([string]$Root, [string]$Name, [string]$Player, [string]$Address, [string]$Until = 'PROBE done', [int]$TimeoutSeconds = 110, [scriptblock]$WhileLoading) {
    $log = "$Root\BepInEx\LogOutput.log"
    if (Test-Path $log) { Remove-Item $log }
    $env:NARCONET_SHOT = "$Root\$Name.png"
    $game = Start-Process "$Root\EscapeFromTarkov.exe" -WorkingDirectory $Root -PassThru -ArgumentList @(
        "-token=$Player", "-config={'BackendUrl':'$Address','Version':'live','MatchingVersion':'live'}")
    try {
        $end = (Get-Date).AddSeconds($TimeoutSeconds)
        do {
            Start-Sleep -Milliseconds 500
            $text = (Test-Path $log) ? "$(Get-Content $log -Raw)" : ''
            if ($WhileLoading -and $text.Contains('NarcoNet plugin loaded')) {
                Start-Sleep 5 # The first requests are answered by now, and the game's menu is not there yet.
                & $WhileLoading
                $WhileLoading = $null
            }
        } until ($text.Contains($Until) -or $game.HasExited -or (Get-Date) -gt $end)
        if ($Until -eq 'EXIT' -and $game.HasExited) { $text += "`nCHECK the game ended by itself" }
    }
    finally {
        if (-not $game.HasExited) { $game.Kill(); $game.WaitForExit(10000) | Out-Null }
    }
    if (Test-Path $log) { Copy-Item $log "$Root\$Name.log" }
    $text
}
