<#
Starts the real game with Dynamic Maps and NarcoNet's patcher, and looks in the log whether the mod starts with the
server's values, whether a locked setting is put back, and takes a picture of the F12 menu. It has its own BepInEx and
NarcoNet_Data in the temp directory: the plugins and settings of the SPT install are not touched. Needs no server.
    dotnet build NarcoNet.Patcher -c Release; dotnet build NarcoNet -c Release -p:DeployAfterBuild=false; dotnet build tests/game/probe -c Release
    pwsh tests/game/settings-check.ps1
#>
param([string]$SptPath = 'H:\SPT5', [int]$TimeoutSeconds = 90)
$ErrorActionPreference = 'Stop'
$repo = Split-Path (Split-Path $PSScriptRoot)
$root = Join-Path ([IO.Path]::GetTempPath()) "narconet-settings-check-$PID"
$bep = "$root\BepInEx"
$player = '0123456789abcdef01234567'; $server = 'aaaaaaaa-1111-1111-1111-111111111111'
$address = 'https://127.0.0.1:6999' # Nothing answers there.
$maps = 'com.mpstark.dynamicmaps.cfg'; $probe = 'com.madmanbeavis.narconet.probe.cfg'
$expected = @('PROBE loaded with bosses=false corner=BottomRight', 'PROBE locked number is 7 after a change to 3', 'PROBE done')
$rules = @{
    format = 1; files = @(@{ file = 'com.madmanbeavis.narconet.hiddenprobe.cfg'; menu = 'hidden' })
    settings = @(
        @{ file = $maps; section = '2. Dynamic Markers'; key = 'Show Boss Markers'; value = 'false'; rule = 'locked'; round = 1; menu = 'greyed' }
        @{ file = $maps; section = '5. Mini-map'; key = 'Mini-map position'; value = 'BottomRight'; rule = 'start'; round = 1; menu = 'shown' }
        @{ file = $probe; section = 'Section'; key = 'Locked number'; value = '7'; rule = 'locked'; round = 1; menu = 'greyed' }
        @{ file = $probe; section = 'Section'; key = 'Hidden one'; rule = 'own'; round = 1; menu = 'hidden' }
    )
}
if (Get-Process EscapeFromTarkov -ErrorAction SilentlyContinue) { throw 'The game is running already. Close it first.' }

New-Item -ItemType Directory "$bep\plugins\MadManBeavis-NarcoNet", "$bep\patchers\MadManBeavis-NarcoNet", "$bep\config", "$root\NarcoNet_Data" | Out-Null
foreach ($part in 'core', 'interop', 'unity-libs', 'cache', 'patchers\sptushonka-prepatch.dll', 'plugins\sptushonka', 'plugins\mpstark-dynamicmaps') {
    if (Test-Path "$SptPath\BepInEx\$part") { Copy-Item "$SptPath\BepInEx\$part" "$bep\$part" -Recurse }
}
@"
[2. Dynamic Markers]
Show Boss Markers = true

[5. Mini-map]
Mini-map position = TopRight
"@ | Set-Content "$bep\config\$maps"
"[General]`nPlugin collapsed default = false" | Set-Content "$bep\config\com.bepis.bepinex.configurationmanager.cfg"
Copy-Item "$repo\NarcoNet.Patcher\bin\Release\NarcoNet.Patcher.dll" "$bep\patchers\MadManBeavis-NarcoNet"
Copy-Item "$repo\tests\game\probe\bin\Release\NarcoNet.Probe.dll" "$bep\plugins"
foreach ($part in 'NarcoNet', 'NarcoNet.UI', 'NarcoNet.Utilities') {
    Copy-Item "$repo\$part\bin\Release\$part.dll" "$bep\plugins\MadManBeavis-NarcoNet"
}
ConvertTo-Json -Depth 8 @{ format = 1; addresses = @{ $address = $server }; servers = @{ $server = @{ $player = $rules } } } |
    Set-Content "$root\NarcoNet_Data\Settings.json"

$env:NARCONET_SHOT = "$root\f12.png"
$game = Start-Process "$SptPath\EscapeFromTarkov.exe" -WorkingDirectory $SptPath -PassThru -ArgumentList @(
    '--doorstop-target-assembly', "`"$bep\core\BepInEx.Unity.IL2CPP.dll`"",
    "-token=$player", "-config={'BackendUrl':'$address','Version':'live','MatchingVersion':'live'}")
try {
    $end = (Get-Date).AddSeconds($TimeoutSeconds)
    do {
        Start-Sleep -Milliseconds 500
        $log = if (Test-Path "$bep\LogOutput.log") { Get-Content "$bep\LogOutput.log" -Raw } else { '' }
        $missing = @($expected | Where-Object { -not "$log".Contains($_) })
    } while ($missing -and -not $game.HasExited -and (Get-Date) -lt $end)
}
finally {
    if (-not $game.HasExited) { $game.Kill(); $game.WaitForExit(10000) | Out-Null }
}
"log: $bep\LogOutput.log"; "picture: $root\f12.png"
Select-String "$bep\LogOutput.log" -Pattern 'PROBE|NarcoNet' | ForEach-Object Line
Get-ChildItem "$root\NarcoNet_Data" | ForEach-Object Name
if ($missing) { $missing | ForEach-Object { "missing: $_" }; 'FAIL'; exit 1 } else { 'PASS' }
