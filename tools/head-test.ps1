# Regression for the actual private method invoked by Limb.Draw. Real game sheet math,
# synthetic characters, no graphics device, no textures copied and no campaign opened.
param([Parameter(Mandatory)][string]$Game,[string]$Assembly='obj/PetraptorCrew.dll')
$ErrorActionPreference='Stop'
$root=(Resolve-Path -LiteralPath "$PSScriptRoot/..").Path
foreach($name in 'XNATypes','BarotraumaCore','MonoGame.Framework.Windows.NetStandard','Farseer.NetStandard','0Harmony','Barotrauma') { [void][Reflection.Assembly]::LoadFrom((Join-Path $Game "$name.dll")) }
$mod=[Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $Assembly).Path)
function New-HeadFixture([type]$Type){ [Runtime.CompilerServices.RuntimeHelpers]::GetUninitializedObject($Type) }
function Set-HeadField($obj,[string]$name,$val){
 $field=[HarmonyLib.AccessTools]::Field($obj.GetType(),$name)
 if(!$field){$field=[HarmonyLib.AccessTools]::Field($obj.GetType(),"<$name>k__BackingField")}
 if(!$field){throw "Field missing $name"}
 $field.SetValue($obj,$val)
}
function New-HeadCharacter([string]$species,[string]$job){
 $c=New-HeadFixture ([Barotrauma.Character]);$cp=New-HeadFixture ([Barotrauma.CharacterParams]); Set-HeadField $cp 'SpeciesName' ([Barotrauma.Identifier]::new($species));Set-HeadField $c 'Params' $cp
 $info=New-HeadFixture ([Barotrauma.CharacterInfo]); $prefab=New-HeadFixture ([Barotrauma.JobPrefab]);Set-HeadField $prefab 'Identifier' ([Barotrauma.Identifier]::new($job)); $career=New-HeadFixture ([Barotrauma.Job]);Set-HeadField $career 'prefab' $prefab;$info.Job=$career
 $preset=New-HeadFixture ([Barotrauma.CharacterInfo+HeadPreset]);Set-HeadField $preset 'SheetIndex' ([Microsoft.Xna.Framework.Vector2]::new(2,1));$head=New-HeadFixture ([Barotrauma.CharacterInfo+HeadInfo]);Set-HeadField $head 'Preset' $preset;Set-HeadField $info 'head' $head;Set-HeadField $c 'info' $info
 $l=New-HeadFixture ([Barotrauma.Limb]);Set-HeadField $l 'character' $c;Set-HeadField $l 'type' ([Barotrauma.LimbType]::Head);$l
}
$h=[HarmonyLib.Harmony]::new('ptc.offline.head');$draw=[HarmonyLib.AccessTools]::DeclaredMethod([Barotrauma.Limb],'CalculateHeadPosition');$bad=0
try {
 $mod.GetType('PetraptorCrew.Ptc').GetMethod('Install',[Reflection.BindingFlags]'Static,NonPublic').Invoke($null,@($h))
 foreach ($stage in 'juvenile','subadult','adult','prime','veteran') {
  $xml=if($stage -eq 'juvenile'){Join-Path $Game 'Content/Characters/Variants/Mudraptor_pet/Mudraptor_pet.xml'}else{Join-Path $root "Content/ptc_$stage.xml"}
  $variant=([xml](Get-Content -Raw -LiteralPath $xml)).DocumentElement;$species=$variant.speciesname;$parent=$variant.inherit
  $rag=[xml](Get-Content -Raw -LiteralPath (Join-Path $Game "Content/Characters/$parent/Ragdolls/${parent}DefaultRagdoll.xml"))
  $rect=[int[]]$rag.SelectSingleNode('//limb[@type="Head"]/deformablesprite').sourcerect.Split(',');$expected=[Microsoft.Xna.Framework.Rectangle]::new($rect[0],$rect[1],$rect[2],$rect[3]);$part=New-HeadCharacter $species 'ptc_raptor'
  $sprite=New-HeadFixture ([Barotrauma.Sprite]);$sprite.SourceRect=$expected
  foreach($frame in 1..4){$draw.Invoke($part,@($sprite))}
  $ok=$sprite.SourceRect.Equals($expected); if(!$ok){$bad++};"$stage match=$ok expected=$expected read=$($sprite.SourceRect)"
 }
 foreach($pair in @(@('human','captain'),@('human','ptc_raptor'),@('mudraptor_pet','captain'))){
  $part=New-HeadCharacter $pair[0] $pair[1];$sprite.SourceRect=$expected;$draw.Invoke($part,@($sprite));if($sprite.SourceRect.X -ne 2*$rect[2] -or $sprite.SourceRect.Y -ne $rect[3]){throw 'Non-crew head was changed'}
 }
 if($bad){throw "Wrong upper head crop on $bad/5 stages"};'PASS 5 head rectangles retained through repeated native sheet selection, 3 negative controls'
}finally{$h.UnpatchSelf()}
