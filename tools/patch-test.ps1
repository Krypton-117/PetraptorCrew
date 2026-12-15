param([Parameter(Mandatory)][string]$Game, [string]$Assembly='obj\PetraptorCrew.dll')
# A throwaway PowerShell process: no game process, settings, saves or plugin approvals involved.
$ErrorActionPreference='Stop'
$root=(Resolve-Path -LiteralPath "$PSScriptRoot\..").Path
Push-Location -LiteralPath $root
$initial=[Environment]::CurrentDirectory
try {
 [Environment]::CurrentDirectory=$root
 foreach($name in 'XNATypes','BarotraumaCore','MonoGame.Framework.Windows.NetStandard','Farseer.NetStandard','0Harmony','Barotrauma') { [void][Reflection.Assembly]::LoadFrom("$Game\$name.dll") }
 $plugin=[Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $Assembly).Path)
 $attr=$plugin.GetCustomAttributesData(); if(!($attr|Where-Object {$_.AttributeType.Name -eq 'AssemblyCompanyAttribute'}) -or !($attr|Where-Object {$_.AttributeType.Name -eq 'AssemblyMetadataAttribute' -and $_.ConstructorArguments[0].Value -eq 'GameVersion' -and $_.ConstructorArguments[1].Value -eq '1.15.38.1'})){throw 'Plugin metadata incomplete'}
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
