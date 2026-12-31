<#
Starts a copy of the SPT server with Fika and this NarcoNet, and then the standalone client and the real game against it:
as an ordinary player, as an admin, as a former admin and as a raid host. Takes about six minutes. The SPT install is
only read. The copy listens on this PC only, and Fika's Discord webhook is off.
    foreach ($p in 'NarcoNet.Server', 'NarcoNet.Patcher', 'NarcoNet', 'tests/game/probe', 'tests/game/headless') { dotnet build $p -c Release }
    pwsh tests/game/sync-check.ps1 -StandaloneClient <NarcoNetSync.exe> [-Only player-first,player-again]
#>
param([string]$SptPath = 'H:\SPT5', [int]$Port = 6975, [string]$StandaloneClient, [string]$Only, [switch]$Keep)
. "$PSScriptRoot\common.ps1"
$root = Join-Path ([IO.Path]::GetTempPath()) "narconet-sync-check-$PID"
$game = "$root\game"; $runtime = "$root\server\SPT_Runtime"; $mods = "$runtime\user\mods"; $mod = "$mods\NarcoNet-Server"
$fikaFile = "$mods\fika-server\assets\configs\fika.jsonc"
$address = "https://127.0.0.1:$Port"
$admin = 'aaaaaaaaaaaaaaaaaaaaaaaa'; $friend = 'bbbbbbbbbbbbbbbbbbbbbbbb'; $host_ = 'cccccccccccccccccccccccc'
if (Get-NetTCPConnection -LocalPort $Port -State Listen -ErrorAction SilentlyContinue) { throw "Port $Port is in use." }
$script:failed = 0

function Test-Text([string]$Name, [string]$Text, [string[]]$Expected, [string[]]$Unexpected = @()) {
    $wrong = @($Expected | Where-Object { -not $Text.Contains($_) } | ForEach-Object { "missing: $_" })
    $wrong += @($Unexpected | Where-Object { $Text.Contains($_) } | ForEach-Object { "should not be there: $_" })
    if ($wrong) {
        $script:failed++
        "FAIL $Name"
        $wrong | ForEach-Object { "     $_" }
        $Text -split "`n" | Select-String 'PROBE|NarcoNet\]|settings.yaml|CHECK' | Select-Object -Last 25 | ForEach-Object { "     | $($_.Line)" }
    }
    else { "ok   $Name" }
}

function Set-Rules([int]$Number, [string]$Extra = '', [string]$ForEveryone = '') {
    $script:number = $Number
    @"
everyone:
  ${maps}:
    "2. Dynamic Markers":
      Show Boss Markers: { value: false, rule: locked }
    "5. Mini-map":
      Mini-map position: { value: BottomLeft, rule: start }
  com.madmanbeavis.narconet.probe.cfg:
    Section:
      Locked number: { value: $Number, rule: locked }
      Hidden one: { f12: hidden }
  com.madmanbeavis.narconet.hiddenprobe.cfg: { f12: hidden }
$ForEveryone
admin:
  ${maps}:
    "2. Dynamic Markers":
      Show Boss Markers: { rule: own }
  com.madmanbeavis.narconet.probe.cfg:
    Section:
      Hidden one: { f12: shown }
  com.madmanbeavis.narconet.hiddenprobe.cfg: { f12: shown }
headless:
  com.madmanbeavis.narconet.probe.cfg:
    Section:
      Locked number: { value: 4, rule: locked }
$Extra
"@ | Set-Content "$mod\settings.yaml"
}

function Set-Admins([string[]]$Ids) {
    $fika = Get-Content $fikaFile -Raw | ConvertFrom-Json
    $fika.server.adminIds = @($Ids)
    $fika | ConvertTo-Json -Depth 20 | Set-Content $fikaFile
}

function Test-Game([string]$Name, [string]$Player, [string[]]$Expected, [string[]]$Unexpected = @(), [string]$Until = 'PROBE done', [scriptblock]$WhileLoading) {
    if ($Only -and $Name -notin $Only.Split(',')) { return }
    Test-Text $Name (Invoke-Game $game $Name $Player $address $Until -WhileLoading $WhileLoading) $Expected $Unexpected
}

# The server's copy, without the user's mods and with accounts that only exist here.
$copies = @(
    { robocopy "$using:SptPath\SPT_Runtime" $using:runtime /E /MT:8 /XD "$using:SptPath\SPT_Runtime\user" /NFL /NDL /NJH /NJS /NP | Out-Null }
    { . "$using:PSScriptRoot\common.ps1"; New-GameFolder $using:SptPath $using:game }
) | ForEach-Object { Start-ThreadJob $_ }
$copies | Receive-Job -Wait -AutoRemoveJob
New-Item -ItemType Directory $mods, "$runtime\user\profiles", "$root\server\BepInEx\plugins\Synced", "$game\BepInEx\plugins\Synced" -Force | Out-Null
'x' | Set-Content "$root\server\BepInEx\plugins\Synced\file.txt"; Copy-Item "$root\server\BepInEx\plugins\Synced\file.txt" "$game\BepInEx\plugins\Synced"
foreach ($folder in "$root\server", $game) {
    New-Item -ItemType Directory "$folder\BepInEx\config\Synced" | Out-Null
    foreach ($name in 'whole', 'ruled') { "[S]`nKey = 1" | Set-Content "$folder\BepInEx\config\Synced\$name.cfg" }
}
Copy-Item "$SptPath\SPT_Runtime\user\mods\fika-server" $mods -Recurse
Copy-Item "$repo\NarcoNet.Server\Build\SPT_Runtime\user\mods\NarcoNet-Server" $mods -Recurse
$account = Get-ChildItem "$SptPath\SPT_Runtime\user\profiles\*.json" | Select-Object -First 1
foreach ($id in $admin, $friend, $host_) { (Get-Content $account -Raw).Replace($account.BaseName, $id) | Set-Content "$runtime\user\profiles\$id.json" }
$fika = Get-Content $fikaFile -Raw | ConvertFrom-Json
$fika.server.webhook.enabled = $false; $fika.server.webhook.url = ''
$fika.server.SPT.http.ip = $fika.server.SPT.http.backendIp = '127.0.0.1'
$fika.server.SPT.http.port = $fika.server.SPT.http.backendPort = $Port
$fika | ConvertTo-Json -Depth 20 | Set-Content $fikaFile
Set-Admins $admin
@"
syncPaths:
  - BepInEx/plugins/Synced
  - BepInEx/config/Synced
exclusions: []
profiles:
  headless: { exclusions: { add: [] } }
  admin: { fikaAdmins: true }
"@ | Set-Content "$mod\config.yaml"
Set-Rules 7

$serverLog = "$root\server.log"
$server = Start-Process "$runtime\SPT.Server.exe" -WorkingDirectory $runtime -PassThru -WindowStyle Hidden -RedirectStandardOutput $serverLog -RedirectStandardError "$serverLog.err"
try {
    $end = (Get-Date).AddSeconds(90)
    do { Start-Sleep -Milliseconds 500 } until ("$(Get-Content $serverLog -Raw)" -match 'Server has started' -or $server.HasExited -or (Get-Date) -gt $end)

    if ($StandaloneClient) {
        function Get-Stored([string]$Player, [string]$Folder = $Player) {
            New-Item -ItemType Directory "$root\$Folder\BepInEx\plugins" -Force | Out-Null
            & $StandaloneClient --server $address --game-dir "$root\$Folder" --player $Player --force 2>&1 | Set-Content "$root\$Folder.txt"
            "exit=$LASTEXITCODE " + ((Get-Content "$root\$Folder\NarcoNet_Data\Settings.json" -Raw -ErrorAction SilentlyContinue) -replace '\s+', '')
        }
        $bosses = '"key":"ShowBossMarkers","value":"false"'
        Test-Text 'standalone player' (Get-Stored $friend) @('exit=0', $bosses, '"value":"7"', $address) @('"value":"4"')
        Test-Text 'standalone admin' (Get-Stored $admin) @('exit=0', '"value":"7"') @($bosses)
        Set-Rules 8 "  oops.cfg: { a: { b: { value: 1, rule: lokced } } }"
        Test-Text 'a mistake keeps the old rules' (Get-Stored $friend 'mistake') @('exit=0', $bosses, '"value":"7"') @('"value":"8"')
        Test-Text 'a mistake is in the log' ((Get-Content $serverLog -Raw) -replace "`e\[[0-9;]*m" -replace '\s+', ' ') @('settings.yaml', 'lokced')
        Set-Rules 8
        Test-Text 'a change counts at once' (Get-Stored $friend) @('exit=0', '"value":"8"')
        Set-Rules 7
    }

    # A restart is asked for once, because the owner's rules changed values here.
    Test-Game 'player-first' $friend @('PROBE loaded bosses=true corner=TopRight number=5',
        'PROBE synced id=same window=True bosses=false corner=BottomLeft number=7', 'changed to 3 and true: bosses=false corner=BottomLeft number=7')
    # The player's own choice after a starting value stays.
    $cfg = "$game\BepInEx\config\$maps"
    (Get-Content $cfg -Raw).Replace('Mini-map position = BottomLeft', 'Mini-map position = TopLeft') | Set-Content $cfg
    Test-Game 'player-again' $friend @('PROBE loaded bosses=false corner=TopLeft number=7', 'synced id=same window=False bosses=false corner=TopLeft number=7')
    # Another account on the same PC, who may decide about bosses.
    Test-Game 'admin' $admin @('synced id=same window=False', 'changed to 3 and true: bosses=true corner=TopLeft number=7')
    Test-Game 'player-after-admin' $friend @('PROBE loaded bosses=false corner=TopLeft number=7', 'window=False', 'true: bosses=false')
    Test-Game 'admin-again' $admin @('window=False', 'true: bosses=true')
    Set-Admins @()
    Test-Game 'former-admin' $admin @('PROBE loaded bosses=true', 'window=True bosses=false', 'true: bosses=false')
    Set-Rules 8
    Test-Game 'owner-change' $friend @('PROBE loaded bosses=false corner=TopLeft number=7', 'window=True', 'number=8')
    Test-Game 'owner-change-again' $friend @('PROBE loaded bosses=false corner=TopLeft number=8', 'window=False')
    # The first rule for a file takes it out of the listing. That is not a file the server dropped.
    Test-Game 'rule-while-loading' $friend @('window=False') -WhileLoading { Set-Rules $script:number -ForEveryone '  Synced/ruled.cfg: { S: { Key: { value: 1, rule: locked } } }' }
    if ((-not $Only -or $Only -match 'rule-while-loading') -and (Get-Content "$game\NarcoNet_Data\RemoteHashes_Raw.txt" -Raw) -match 'ruled.cfg') {
        $failed++; 'FAIL rule-while-loading: the rule was saved too late to test anything'
    }
    # A raid host has nobody to press a button.
    Copy-Item "$repo\tests\game\headless\bin\Release\NarcoNet.HeadlessProbe.dll" "$game\BepInEx\plugins"
    Test-Game 'headless-first' $host_ @('PROBE loaded', 'number=8', 'The server changed settings of mods here, restarting', 'CHECK the game ended by itself') -Until 'EXIT'
    Test-Game 'headless-again' $host_ @('number=4', 'window=False', 'PROBE done') @('restarting')
}
finally {
    if (-not $server.HasExited) { Stop-Process -Id $server.Id -Force; $server.WaitForExit(10000) | Out-Null }
    if ($Keep) { "kept: $root" }
    else {
        Remove-GameFolder $game
        Remove-Item $root -Recurse -Force
    }
}
if ($failed) { "FAIL ($failed)"; exit 1 } else { 'PASS' }
