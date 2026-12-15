param([Parameter(Mandatory)][string]$Game,[string]$Package='.')
$ErrorActionPreference='Stop'
$root=(Resolve-Path -LiteralPath "$PSScriptRoot\..").Path
Push-Location -LiteralPath $root
$initial=[Environment]::CurrentDirectory
try {
 $path=(Resolve-Path -LiteralPath "$Package\filelist.xml").Path
 [Environment]::CurrentDirectory=$Game
 foreach($name in 'XNATypes','BarotraumaCore','MonoGame.Framework.Windows.NetStandard','Farseer.NetStandard','0Harmony','Barotrauma') { [void][Reflection.Assembly]::LoadFrom("$Game\$name.dll") }
 # Parse the package with the installed client. Do not enable it or touch any approval status.
 $result=[Barotrauma.ContentPackage]::TryLoad($path)
 $packageObj=$null
 if(!$result.TryUnwrapSuccess([ref]$packageObj)) { $loadError=$null;[void]$result.TryUnwrapFailure([ref]$loadError);throw $loadError }
 "Name $($packageObj.Name), hash $($packageObj.Hash)"
 foreach($failure in $packageObj.FatalLoadErrors){$failure|Format-List *}
 foreach($file in $packageObj.AllFiles){$file.GetType().Name+' '+[IO.Path]::GetFileName($file.Path.Value)}
 if($packageObj.HasAnyErrors -or $packageObj.Files.Length -ne 24 -or @($packageObj.AllFiles|Where-Object {$_.GetType().Name -eq 'DynamicallyLoadedFile'}).Count -ne 0){throw 'ContentFile validation failed.'}
 $metadata=($packageObj.AllFiles|Where-Object {$_ -is [Barotrauma.PluginInfoFile]}).MainAssemblyInfos
 if($metadata.Length -ne 1 -or !$metadata[0].ShoudLoad()){throw 'No matching Windows/Client plugin'}
 'PASS 24 native content entries and Windows client plugin metadata (manifest only)'
 # Exercise the actual character merger, not an approximation of its inheritance rules.
 $parent=[Barotrauma.ContentXElement]::new($null,[Xml.Linq.XElement]::Load((Join-Path $Game 'Content/Characters/Mudraptor/Mudraptor.xml')))
 $baseAI=$parent.Element.Element('ai')
 foreach($body in 'subadult','adult','prime','veteran') {
    $variant=[Barotrauma.ContentXElement]::new($null,[Xml.Linq.XElement]::Load((Join-Path (Split-Path $path) "Content/ptc_$body.xml")))
    $merged=[Barotrauma.CharacterParams]::CreateVariantXml($variant,$parent)
    $ai=$merged.Element('ai')
    if($null -eq $ai.Element('SwarmBehavior') -or $null -eq $ai.Element('petbehavior') -or $ai.Attribute('canopendoors').Value -ne 'true' -or @($ai.Elements('target')).Count -ne 20){throw "Incomplete animal configuration $body"}
    foreach($orig in $baseAI.Elements('target')) {
        $tag=$orig.Attribute('tag').Value
        $match=@($ai.Elements('target') | Where-Object {$_.Attribute('tag').Value -eq $tag})
        $state=if($body -eq 'veteran' -and $tag -eq 'tigerthresher'){'Aggressive'}else{$orig.Attribute('state').Value}
        if($match.Count -ne 1 -or $match[0].Attribute('state').Value -ne $state -or $match[0].Attribute('priority').Value -ne $orig.Attribute('priority').Value){throw "Wrong target for $body / $tag"}
    }
    $strength=if($body -eq 'veteran'){490}else{240}
    if([int]$ai.Attribute('combatstrength').Value -ne $strength){throw "Wrong animal strength $body"}
    "PASS engine variant $body 20 distinct targets, swarm, pet care, doors, strength $strength"
 }
}finally{[Environment]::CurrentDirectory=$initial; Pop-Location}
