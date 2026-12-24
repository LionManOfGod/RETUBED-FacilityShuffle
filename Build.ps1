$ErrorActionPreference='Stop'
$root=Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$core="$root\recompdata\mods\BepInEx\core"
$refs=Get-ChildItem "$root\recompdata\game\RETUBED_Data\Managed\*.dll","$core\BepInEx.dll","$core\0Harmony.dll" | ForEach-Object { "-r:$($_.FullName)" }
$env:DOTNET_ROLL_FORWARD='Major'
& "$root\app\dotnet\dotnet.exe" "$root\app\tools\roslyn\tasks\net6.0\bincore\csc.dll" -noconfig -nologo -nostdlib+ -target:library -optimize+ -nowarn:1701,1702 "-out:$PSScriptRoot\FacilityShuffle.dll" $refs "$PSScriptRoot\Route.cs" "$PSScriptRoot\Plugin.cs" "$PSScriptRoot\Settings.cs" "$PSScriptRoot\Npcs.cs" "$PSScriptRoot\Toggles.cs" "$PSScriptRoot\TierLoot.cs" "$PSScriptRoot\GearRanks.cs" "$PSScriptRoot\GunRooms.cs" "$PSScriptRoot\RoomGuarantee.cs"
if ($LASTEXITCODE) { throw 'Compilation failed' }


