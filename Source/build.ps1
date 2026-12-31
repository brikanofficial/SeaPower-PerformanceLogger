# Builds the logger and its tests, runs the tests in .NET Framework and in the game's own Mono runtime (the game stays closed or open, it is not touched).
# -Package copies the new DLL into ..\Install\Mod Performance Logger. Nothing is written to the game folder.
# -Tools also builds the tools in harness: scan.exe (scan\out) and InMono.exe (inmono).
# -Game: the game folder, if it is not in one of the usual Steam folders. -Out: where the build output goes.
param([switch]$Package, [switch]$Tools, [string]$Game = $env:SEAPOWER_GAME, [string]$Out = $(if ($env:PERFLOG_OUT) { $env:PERFLOG_OUT } else { "$env:USERPROFILE\perflogbuild" }))
$ErrorActionPreference = 'Stop'
if (-not $Game) { $Game = 'D:\SteamLibrary\steamapps\common\Sea Power', 'C:\Program Files (x86)\Steam\steamapps\common\Sea Power' | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1 }
if (-not $Game -or -not (Test-Path -LiteralPath "$Game\BepInEx\core\BepInEx.dll")) { throw 'Sea Power with BepInEx not found: pass -Game <game folder> or set SEAPOWER_GAME' }
$b = $Out.Replace('\', '/')
# the DLLs the logger is built against, copied from the installed game (read only there)
New-Item -ItemType Directory -Force "$Out\refs" | Out-Null
foreach ($f in 'BepInEx\core\0Harmony.dll', 'BepInEx\core\BepInEx.dll', 'Sea Power_Data\Managed\UnityEngine.dll', 'Sea Power_Data\Managed\UnityEngine.CoreModule.dll', 'Sea Power_Data\Managed\UnityEngine.PhysicsModule.dll', 'Sea Power_Data\Managed\UnityEngine.IMGUIModule.dll') {
    if (-not (Test-Path -LiteralPath "$Out\refs\$(Split-Path $f -Leaf)")) { Copy-Item -LiteralPath "$Game\$f" -Destination "$Out\refs" }
}
function Build($project, $obj, $bin, $more) {
    $log = & dotnet build $project -c Release -v q --nologo "-p:BaseIntermediateOutputPath=$b/$obj/" "-p:MSBuildProjectExtensionsPath=$b/$obj/" "-p:OutputPath=$b/$bin/" $more 2>&1
    if ($LASTEXITCODE -ne 0) { $log | Select-Object -Last 15; throw "build failed: $project" }
    "built $(Split-Path $project -Leaf)"
}
Build "$PSScriptRoot\ModPerfLog.csproj" 'obj' 'bin' "-p:RefsDir=$b/refs"
Build "$PSScriptRoot\tests\Tests.csproj" 'tobj' 'tbin' "-p:CoreDir=$($Game.Replace('\', '/'))/BepInEx/core"
Build "$PSScriptRoot\harness\host.csproj" 'hobj' 'hostbin' '-p:AppendTargetFrameworkToOutputPath=false'
'--- tests in .NET Framework'; & "$Out\tbin\Tests.exe" | Where-Object { $_ -match '^(FAIL |ALL PASSED|\d+ FAILED)' }; $a = $LASTEXITCODE
$env:SEAPOWER_GAME = $Game      # host.exe looks for the game's Mono runtime there
"--- tests in the game's Mono"; & "$Out\hostbin\host.exe" "$Out\tbin\Tests.exe" | Where-Object { $_ -match '^(FAIL |ALL PASSED|\d+ FAILED)' }; $m = $LASTEXITCODE
if ($a -ne 0 -or $m -ne 0) { throw "tests failed ($a, $m)" }
if ($Tools) {
    Build "$PSScriptRoot\harness\scan.csproj" 'scan/obj' 'scan/out' '-p:AppendTargetFrameworkToOutputPath=false'
    Build "$PSScriptRoot\harness\InMono.csproj" 'iobj' 'inmono' "-p:PerfOut=$b", "-p:RefsDir=$b/refs", '-p:AppendTargetFrameworkToOutputPath=false'
    # Anchor Chain, as R.A.T.S. Keel ships it: mods need it to be loaded by InMono.exe
    $ac = Join-Path (Split-Path (Split-Path $Game)) 'workshop\content\1286220\3835527459\lib\AnchorChain.keel.bin'
    if ((Test-Path -LiteralPath $ac) -and -not (Test-Path -LiteralPath "$Out\refs\AnchorChain.dll")) { Copy-Item -LiteralPath $ac -Destination "$Out\refs\AnchorChain.dll" }
}
if ($Package) { Copy-Item "$Out\bin\ModPerformanceLogger.dll" "$PSScriptRoot\..\Install\Mod Performance Logger\" -Force; 'installable folder updated' }
