#requires -Version 7.0
param([Parameter(Mandatory)][string]$Game)
$ErrorActionPreference='Stop'
$root=(Resolve-Path -LiteralPath "$PSScriptRoot/..").Path
$Game=(Resolve-Path -LiteralPath $Game).Path
Push-Location -LiteralPath $root
try {
 function Invoke-PtcCheck([string]$Name,[string[]]$Options=@()){
  & pwsh -NoProfile -File "tools/$Name.ps1" -Game $Game @Options
  if($LASTEXITCODE){throw "Failed $Name"}
 }
 python -X utf8 -B tools/localization-test.py
 if($LASTEXITCODE){throw 'Text contract failed'}
 Invoke-PtcCheck 'compile'
 Invoke-PtcCheck 'compile' @('-Module','Equip')
 & pwsh -NoProfile -File 'src/Equip/verify.ps1' -ClientRoot $Game
 if($LASTEXITCODE){throw 'Night vision equipment verification failed'}
 Invoke-PtcCheck 'compile' @('-ContactProbe')
 $scratch=New-Item -ItemType Directory -Path (Join-Path $root ('obj/check-'+[Guid]::NewGuid().ToString('N')))
 $pack=New-Item -ItemType Directory -Path (Join-Path $scratch.FullName 'PetraptorCrew')
 foreach($name in 'Assets','Localization','Content','filelist.xml','PluginInfo.xml','obj/PetraptorCrew.dll'){Copy-Item -Recurse -LiteralPath $name -Destination $pack.FullName}
 foreach($name in 'content-test','text-test'){Invoke-PtcCheck $name @('-Package',$pack.FullName)}
 foreach($name in 'head-test','portrait-test','patch-test'){Invoke-PtcCheck $name}
 'PASS. Offline checks only. The verification copy is under obj/.'
}finally{Pop-Location}
