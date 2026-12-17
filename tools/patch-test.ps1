param([Parameter(Mandatory)][string]$Game, [string]$Assembly='obj\PetraptorCrew.dll')
# A throwaway PowerShell process: no game process, settings, saves or plugin approvals involved.
$ErrorActionPreference='Stop'
$root=(Resolve-Path -LiteralPath "$PSScriptRoot\..").Path
Push-Location -LiteralPath $root
$initial=[Environment]::CurrentDirectory
try {
 [Environment]::CurrentDirectory=$root
 foreach($name in 'XNATypes','BarotraumaCore','MonoGame.Framework.Windows.NetStandard','Farseer.NetStandard','0Harmony','Barotrauma') { [void][Reflection.Assembly]::LoadFrom("$Game\$name.dll") }
 $gameVersion=[Reflection.AssemblyName]::GetAssemblyName("$Game\Barotrauma.dll").Version
 $plugin=[Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $Assembly).Path)
 $attr=$plugin.GetCustomAttributesData(); if(!($attr|Where-Object {$_.AttributeType.Name -eq 'AssemblyCompanyAttribute'}) -or !($attr|Where-Object {$_.AttributeType.Name -eq 'AssemblyMetadataAttribute' -and $_.ConstructorArguments[0].Value -eq 'GameVersion' -and $_.ConstructorArguments[1].Value -eq $gameVersion.ToString()})){throw 'Plugin metadata incomplete or targets a different game version'}
 $supports=$plugin.GetType('PetraptorCrew.CrewPlugin').GetMethod('SupportsGameVersion',[Reflection.BindingFlags]'Static,NonPublic')
 foreach($case in @(
  [pscustomobject]@{Version=[version]'1.15.38.1';Expected=$true},
  [pscustomobject]@{Version=[version]'1.15.40.0';Expected=$true},
  [pscustomobject]@{Version=[version]'1.15.37.9';Expected=$false},
  [pscustomobject]@{Version=[version]'1.16.0.0';Expected=$false},
  [pscustomobject]@{Version=[version]'2.0.0.0';Expected=$false}
 )) {
  if([bool]$supports.Invoke($null,@([object]$case.Version)) -ne $case.Expected){throw "Version guard failed for $($case.Version)"}
 }
 $h=[HarmonyLib.Harmony]::new('project.petraptor.localtest')
 try {
  $plugin.GetType('PetraptorCrew.Ptc').GetMethod('Install',[Reflection.BindingFlags]'Static,NonPublic').Invoke($null,@($h))
  $list=@($h.GetPatchedMethods()|ForEach-Object {"$($_.DeclaringType.FullName).$_"}|Sort-Object)
  if($list.Count -lt 30){throw 'Expected all module patches'}
  $list; "PATCH_INSTALL PASS $($list.Count) targets"
 }catch{ $_.Exception.ToString(); throw }finally{ $h.UnpatchSelf() }
 if(@($h.GetPatchedMethods()).Count -ne 0){throw 'Patches remain'}
 'PATCH_UNINSTALL PASS'
}finally{[Environment]::CurrentDirectory=$initial; Pop-Location}
