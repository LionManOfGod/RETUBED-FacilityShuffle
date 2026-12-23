[CmdletBinding()]
param(
    # Each case is "seed,stage (0-5),size,enemies". A fifth number turns options
    # off: 1 map order, 2 difficulty, 4 loot, 8 gun rooms, 16 new blueprints,
    # 32 keep taking, 64 alarm. Add them together.
    [string[]]$Cases = $(foreach ($set in '101,50,0','202,100,200','303,200,400') { $v = $set -split ','; 0..5 | ForEach-Object { "$($v[0]),$_,$($v[1]),$($v[2])" } }),
    [string]$SourceSlot,
    [string[]]$Also = @(),
    [int]$Seconds = 300
)
# Generates levels in the real game with a disposable save and loader.
$ErrorActionPreference = 'Stop'
$project = Split-Path -Parent $PSScriptRoot
$root = Split-Path -Parent (Split-Path -Parent $project)
$game = "$root\recompdata\game"; $core = "$root\recompdata\mods\BepInEx\core"
if (Get-Process RETUBED -ErrorAction SilentlyContinue | Where-Object Path -eq "$game\RETUBED.exe") { throw 'Close the game first.' }
$lab = "$project\build\lab\$(Get-Date -Format yyyyMMdd-HHmmss)"; $loader = "$lab\BepInEx"
New-Item -ItemType Directory -Force "$loader\core","$loader\plugins","$lab\user\SaveData","$lab\logs" | Out-Null
Copy-Item "$core\*.dll" "$loader\core"
Copy-Item "$project\FacilityShuffle.dll" "$loader\plugins"
foreach ($dll in $Also) { Copy-Item $dll "$loader\plugins" }
$refs = Get-ChildItem "$game\RETUBED_Data\Managed\*.dll","$core\BepInEx.dll","$core\0Harmony.dll" | ForEach-Object { "-r:$($_.FullName)" }
$env:DOTNET_ROLL_FORWARD = 'Major'
& "$root\app\dotnet\dotnet.exe" "$root\app\tools\roslyn\tasks\net6.0\bincore\csc.dll" -noconfig -nologo -nostdlib+ -target:library '-nowarn:1701,1702' "-out:$loader\plugins\Probe.dll" $refs "$PSScriptRoot\Probe.cs"
if ($LASTEXITCODE) { throw 'Probe compilation failed' }
if ($SourceSlot) { Copy-Item -LiteralPath $SourceSlot "$lab\user\SaveData\Profile1" -Recurse }
'{"ints": {"Footlong_SaveProfileIndex": 1}, "strings": {}}' | Set-Content "$lab\user\recomp_prefs.json"
$info = [Diagnostics.ProcessStartInfo]::new("$root\app\python\python.exe"); $info.UseShellExecute = $false
foreach ($value in "$game\launch.py",'--hub','--desktop','--no-sound','--','--doorstop-enabled','true','--doorstop-target-assembly',
    "$loader\core\BepInEx.Preloader.dll",'-recomp-userdata',"$lab\user",'-screen-fullscreen','0','-screen-width','640','-screen-height','360') { $info.ArgumentList.Add($value) }
$info.Environment['SHUFFLE_PROBE'] = $Cases -join ';'
$info.Environment['RETUBED_LOGS'] = "$lab\logs"; $info.Environment['RECOMPLAUNCHER_DATA'] = $lab
$info.RedirectStandardOutput = $true
$process = [Diagnostics.Process]::Start($info)
$null = $process.StandardOutput.ReadToEndAsync()
if (!$process.WaitForExit($Seconds * 1000)) { $process.Kill($true); $timeout = $true }
$log = Get-ChildItem "$lab\logs" -Filter 'player_*.log' | Select-Object -Last 1
$lines = Get-Content -LiteralPath $log.FullName
$lines -match 'Shuffle Probe\] PROBE|Facility Shuffle\] (Level|Enemies|Seed|Options|Stage|Loot|Gun room)|settings page' | ForEach-Object { $_ -replace '^\[Info\s*:\s*','[' }
$done = @($lines -match 'PROBE \d+,').Count
$lines | Select-String '^\[(Error|Warning)\s*:|Exception' | Group-Object Line | Sort-Object Count -Descending | Select-Object -First 12 | ForEach-Object { "$($_.Count)x $($_.Name)" }
"log $($log.FullName)"
if ($timeout -or $done -ne $Cases.Count) { throw "Only $done of $($Cases.Count) levels finished." }
if ($lines -match 'PROBE \d.*(missing=[1-9]|exits=0)') { throw 'A level is incomplete.' }
"PASS $done levels in $([int]((Get-Date) - $process.StartTime).TotalSeconds)s"
