# Read all plugin strings through Barotrauma's TextFile / TextManager in a fresh process.
param([Parameter(Mandatory)][string]$Game,[string]$Package='.')
$ErrorActionPreference='Stop'
$folder=(Resolve-Path -LiteralPath $Package).Path
$old=[Environment]::CurrentDirectory
try {
 [Environment]::CurrentDirectory=$Game
 foreach($name in 'XNATypes','BarotraumaCore','MonoGame.Framework.Windows.NetStandard','Farseer.NetStandard','0Harmony','Barotrauma'){[void][Reflection.Assembly]::LoadFrom("$Game\$name.dll")}
 $result=[Barotrauma.ContentPackage]::TryLoad("$folder\filelist.xml");$pkg=$null
 if(!$result.TryUnwrapSuccess([ref]$pkg)){throw 'Package load failed'}
 $files=@($pkg.AllFiles | Where-Object {$_ -is [Barotrauma.TextFile]})
 if($files.Count -ne 15){throw 'Expected 15 text packs'}
 foreach($f in $files){$f.LoadFile()}
 $field=[HarmonyLib.AccessTools]::Field([Barotrauma.GameSettings],'currentConfig');$config=$field.GetValue($null)
 $version=[HarmonyLib.AccessTools]::Field([Barotrauma.TextManager],'<LanguageVersion>k__BackingField')
 foreach($code in 'en','zh','zhTW','ja','ru'){
  $count=0
  foreach($section in 'Crew','Equipment','UI'){
   $root=([xml](Get-Content -LiteralPath "$folder\Localization\$section.$code.xml" -Encoding utf8 -Raw)).DocumentElement
   $config.Language=[Barotrauma.LanguageIdentifier]::new([Barotrauma.Identifier]::new($root.language));$field.SetValue($null,$config);$version.SetValue($null,[int]($version.GetValue($null)+1))
   foreach($entry in $root.ChildNodes){
    $tag=$entry.LocalName
    if(![Barotrauma.TextManager]::ContainsTag($tag)){throw "Missing $code $tag"}
    $value=[Barotrauma.TextManager]::Get([string]$tag).Value
    if($value.Trim() -cne $entry.InnerText.Trim()){throw "Mismatch $code $tag read=[$value] expected=[$($entry.InnerText)]"}
    if($tag -in 'ptc.ui.service','ptc.ui.settlement','ptc.ui.physics_error'){[void]([string]::Format($value,[object[]]@(1.2,3,4,5,6)))}
    $count++
   }
  }
  if($count -ne 176){throw "Unexpected key count $count"}
  "PASS native $code $count texts and 3 formatted labels"
 }
}finally{[Environment]::CurrentDirectory=$old}
