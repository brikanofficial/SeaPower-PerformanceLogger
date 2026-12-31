# For InMono.cs: set PL_GAME to the copy before running it.
# A copy of the game's code for tests outside Unity: static starters that need the engine are emptied. Only the copy is changed.
param([string]$Game = $(if ($env:SEAPOWER_GAME) { $env:SEAPOWER_GAME } else { 'D:\SteamLibrary\steamapps\common\Sea Power' }), [string]$Out = $(if ($env:PERFLOG_OUT) { $env:PERFLOG_OUT } else { "$env:USERPROFILE\perflogbuild" }))
Add-Type -Path "$Out\scan\out\Mono.Cecil.dll"
$src="$Game\Sea Power_Data\Managed\Seapower-Scripts.dll"
$r=[Mono.Cecil.DefaultAssemblyResolver]::new(); $r.AddSearchDirectory((Split-Path $src)); $m=[Mono.Cecil.ModuleDefinition]::ReadModule($src,[Mono.Cecil.ReaderParameters]@{InMemory=$true;AssemblyResolver=$r}); $n=0
foreach($t in $m.GetTypes()){ foreach($c in @($t.Methods | ? { $_.Name -eq '.cctor' })){ if($t.Name -notmatch '<>c'){ $c.Body.Instructions.Clear(); $c.Body.Variables.Clear(); $c.Body.ExceptionHandlers.Clear(); $c.Body.Instructions.Add([Mono.Cecil.Cil.Instruction]::Create([Mono.Cecil.Cil.OpCodes]::Ret)); $n++ } } }
New-Item -ItemType Directory -Force "$Out\gamecopy" | Out-Null; $m.Write("$Out\gamecopy\Seapower-Scripts.dll"); "$n static starters emptied"
