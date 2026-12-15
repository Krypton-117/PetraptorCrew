param([Parameter(Mandatory)][string]$Game,[string]$Assembly="$PSScriptRoot/../obj/PetraptorCrew.dll")
$ErrorActionPreference='Stop'
$root=(Resolve-Path "$PSScriptRoot/..").Path
foreach($n in 'XNATypes','BarotraumaCore','MonoGame.Framework.Windows.NetStandard','Farseer.NetStandard','0Harmony','Barotrauma'){[void][Reflection.Assembly]::LoadFrom("$Game\$n.dll")}
$mod=[Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $Assembly).Path)
[void][Reflection.Assembly]::LoadFrom("$root\obj\ContactProbe.dll")
try{[PetraptorTests.ContactProbe]::Portraits($mod,$Game,$root)}catch{$_.Exception.ToString();throw}
