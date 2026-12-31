<#
Starts the real game with Dynamic Maps and NarcoNet, and looks in the log whether the mod starts with the server's
values, whether a locked setting is put back, and takes a picture of the F12 menu. Needs no server and takes about two and a half minutes.
    foreach ($p in 'NarcoNet.Patcher', 'NarcoNet', 'tests/game/probe') { dotnet build $p -c Release }
    pwsh tests/game/settings-check.ps1
#>
param([string]$SptPath = 'H:\SPT5', [switch]$Keep)
. "$PSScriptRoot\common.ps1"
$root = Join-Path ([IO.Path]::GetTempPath()) "narconet-settings-check-$PID"
$probe = 'com.madmanbeavis.narconet.probe.cfg'
$player = '0123456789abcdef01234567'; $server = 'aaaaaaaa-1111-1111-1111-111111111111'
$address = 'https://127.0.0.1:6999' # Nothing answers there.
$expected = 'PROBE loaded bosses=false corner=BottomRight number=7', 'PROBE changed to 3 and true: bosses=false corner=BottomRight number=7', 'PROBE done'
$rules = @{
    format = 1; files = @(@{ file = 'com.madmanbeavis.narconet.hiddenprobe.cfg'; menu = 'hidden' })
    settings = @(
        @{ file = $maps; section = '2. Dynamic Markers'; key = 'Show Boss Markers'; value = 'false'; rule = 'locked'; round = 1; menu = 'greyed' }
        @{ file = $maps; section = '5. Mini-map'; key = 'Mini-map position'; value = 'BottomRight'; rule = 'start'; round = 1; menu = 'shown' }
        @{ file = $probe; section = 'Section'; key = 'Locked number'; value = '7'; rule = 'locked'; round = 1; menu = 'greyed' }
        @{ file = $probe; section = 'Section'; key = 'Hidden one'; rule = 'own'; round = 1; menu = 'hidden' }
    )
}
New-GameFolder $SptPath $root
try {
    ConvertTo-Json -Depth 8 @{ format = 1; addresses = @{ $address = $server }; servers = @{ $server = @{ $player = $rules } } } |
        Set-Content "$root\NarcoNet_Data\Settings.json"
    $text = Invoke-Game $root 'f12' $player $address -TimeoutSeconds 200
    $text -split "`n" | Select-String 'PROBE|is set by the server' | ForEach-Object Line
    $missing = @($expected | Where-Object { -not $text.Contains($_) })
    $missing | ForEach-Object { "missing: $_" }
}
finally { if ($Keep) { "kept: $root" } else { Remove-GameFolder $root } }
if ($missing) { 'FAIL'; exit 1 } else { 'PASS' }
