# Offline only. Reads the built module and local client metadata without starting the game.
[CmdletBinding()]
param([Parameter(Mandatory)][Alias('Game')][string]$ClientRoot)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath "$PSScriptRoot/../..").Path
$client = (Resolve-Path -LiteralPath $ClientRoot).Path
function Test-EquipInvariant([bool]$Condition, [string]$Message) {
    if (!$Condition) { throw $Message }
}
function Read-EquipmentXml([string]$Path) {
    $source = if ($Path.StartsWith('Content/Characters/') -or $Path.StartsWith('Content/Items/') -or $Path.StartsWith('Content/UI/')) { $client } else { $root }
    [xml](Get-Content -LiteralPath (Join-Path $source $Path) -Encoding utf8 -Raw)
}
$defs = Read-EquipmentXml 'Content/Equipment.xml'
$items = @($defs.SelectNodes('/Items/Item'))
$ids = 'ptc_armor','ptc_pack','ptc_collar','ptc_tether','ptc_controller'
Test-EquipInvariant ($items.Count -eq 5) 'Unexpected item count'
Test-EquipInvariant ($defs.OuterXml -notmatch 'spawnwith|<spawnitem') 'Automatic gift'
$ingredients = 'organicfiber=5,titaniumaluminiumalloy=4','organicfiber=4,plastic=2,aluminium=2','organicfiber=2,plastic=2','organicfiber=3,steel=1,rubber=1'
$materials = Read-EquipmentXml 'Content/Items/Materials/materials.xml'
$vanilla = Read-EquipmentXml 'Content/Items/Containers/containers.xml'
$capacity = $vanilla.SelectSingleNode('/Items/Item[@identifier="metalcrate"]/ItemContainer').capacity
Test-EquipInvariant ($capacity -eq '20') 'Review the vanilla crate size and both mount indices'
for ($i=0; $i -lt 5; ++$i) {
    $item = $items[$i]
    Test-EquipInvariant ($item.identifier -ceq $ids[$i] -and $item.maxstacksize -eq '1') "Invalid item $i"
    foreach ($sprite in $item.Sprite,$item.InventoryIcon) {
        Test-EquipInvariant ($sprite.texture -ceq '%ModDir%/Assets/Gear.png' -and $sprite.sourcerect -eq "$($i*128),0,128,128") "Atlas rectangle $i"
    }
    if ($i -eq 4) { break }
    $recipe = $item.Fabricate
    Test-EquipInvariant ($recipe.suitablefabricators -eq 'fabricator' -and $recipe.requiresrecipe -ne 'true' -and
        $recipe.requiredtime -eq @(60,30,30,20)[$i] -and $recipe.RequiredSkill.identifier -eq 'mechanical' -and
        $recipe.RequiredSkill.level -eq @(60,40,40,30)[$i]) "Invalid fabricator, time or skill $i"
    $parts = foreach ($part in $recipe.RequiredItem) {
        $id = $part.identifier
        Test-EquipInvariant ($null -ne $materials.SelectSingleNode("/Items/Item[@identifier='$id']")) "Unknown material $id"
        $amount = if ($part.amount) { $part.amount } else { '1' }
        "$id=$amount"
    }
    Test-EquipInvariant (($parts -join ',') -ceq $ingredients[$i]) "Invalid recipe $i"
    Test-EquipInvariant ($item.Pickable.slots -ceq @('Any,OuterClothes','Any,Bag','Any,Headset','Any,Card')[$i]) "Wrong slot $i"
}
Test-EquipInvariant (!$items[4].SelectSingleNode('Fabricate|Price|Deconstruct')) 'Controller economy'
$pack=$items[1].ItemContainer
$collar=$items[2].ItemContainer
$socket=$items[3].ItemContainer
Test-EquipInvariant ($pack.capacity -eq $capacity -and $pack.SubContainer.capacity -eq '2' -and
    $pack.SubContainer.maxstacksize -eq '1' -and $pack.SubContainer.Containable.items -ceq 'crate') 'Pack mounts'
Test-EquipInvariant ($collar.capacity -eq '1' -and $collar.Containable.items -ceq 'flashlight' -and
    (($collar.SubContainer.Containable.items) -join ',') -ceq 'handheldsonar,underwaterscooter') 'Collar sockets'
Test-EquipInvariant ($socket.capacity -eq '1' -and $socket.maxstacksize -eq '1' -and $socket.Containable.items -ceq 'ptc_controller' -and !$socket.SubContainer) 'Tether socket'
foreach ($lang in 'zh','en') {
    $texts = Read-EquipmentXml "Localization/Equipment.$lang.xml"
    Test-EquipInvariant ($texts.infotexts.ChildNodes.Count -eq 10) "Localization count $lang"
    foreach ($id in $ids) {
        foreach ($kind in 'entityname','entitydescription') {
            $node=$texts.SelectSingleNode("/infotexts/$kind.$id")
            Test-EquipInvariant (![string]::IsNullOrWhiteSpace($node.InnerText)) "Missing $lang $kind.$id"
        }
    }
}
foreach ($sprite in $defs.SelectNodes('//*[@texture]')) {
    $file = $sprite.texture.Replace('%ModDir%',$root)
    if (![IO.Path]::IsPathRooted($file)) { $file=Join-Path $client $file }
    $bytes=[IO.File]::ReadAllBytes($file)
    $width=[BitConverter]::ToInt32([byte[]]$bytes[19..16],0)
    $height=[BitConverter]::ToInt32([byte[]]$bytes[23..20],0)
    [int[]]$r=$sprite.sourcerect.Split(',')
    Test-EquipInvariant ($r[0]+$r[2] -le $width -and $r[1]+$r[3] -le $height) "Invalid region in $file"
    if ($sprite.texture.StartsWith('%')) { Test-EquipInvariant ($width -eq 640 -and $height -eq 128) 'Gear.png size' }
}
'PASS XML, native material references, recipe and socket contracts, bilingual keys and sprite bounds'

# Inspect the native theme used by the HUD without instantiating the graphics device.
$theme=Read-EquipmentXml 'Content/UI/style.xml'
foreach ($name in 'GUIButton','SmallFont','ColorInventoryBackground','TextColorNormal','TextColorBright') {
    Test-EquipInvariant ($null -ne $theme.SelectSingleNode("/style/$name")) "Missing native UI style $name"
}
$font=$theme.SelectSingleNode('/style/SmallFont')
$chinese=$font.SelectSingleNode("override[contains(@language,'Simplified Chinese')]")
foreach ($path in $font.file,$chinese.file) {
    Test-EquipInvariant ($path -and (Test-Path -LiteralPath (Join-Path $client $path) -PathType Leaf)) "Missing font $path"
}
$hud=Get-Content -LiteralPath (Join-Path $PSScriptRoot 'Hud.cs') -Raw -Encoding utf8
Test-EquipInvariant ($hud -notmatch 'CanBeSelected\s*=\s*false') 'GUIButton ignores clicks when CanBeSelected is false'
'PASS native UI theme keys, English and Simplified Chinese font files, button selection guard'

$assemblyPath=Join-Path $root 'obj/Equip.dll'
$library=[Reflection.Assembly]::Load([IO.File]::ReadAllBytes($assemblyPath))
$static=[Reflection.BindingFlags]'Static,NonPublic,DeclaredOnly'
$factor=$library.GetType('PetraptorCrew.GearMovement',$true).GetMethod('Factor',$static)
$count=0
Test-EquipInvariant ($factor.GetParameters().Count -eq 6) 'No equipment inputs'
foreach ($mask in 0..63) {
    $v=foreach ($bit in 0..5) { [bool]($mask -band (1 -shl $bit)) }
    $actual=$factor.Invoke($null,[object[]]$v)
    $total=100+10*[int]$v[2]+10*[int]$v[3]+[int]$v[0]*(20*[int]$v[4]+15*[int]$v[1]*[int]$v[5])
    Test-EquipInvariant ([Math]::Abs($actual-$total/100.0) -lt 1e-6) "Unexpected mask $mask"
    ++$count
}
"PASS $count movement cases from $assemblyPath"

# Check parameter names/types that the compiler cannot validate across Harmony hooks.
foreach ($file in '0Harmony','Farseer.NetStandard','MonoGame.Framework.Windows.NetStandard','XNATypes','BarotraumaCore','Barotrauma') {
    $path=Join-Path $client "$file.dll"
    if (Test-Path -LiteralPath $path) { $null=[Reflection.Assembly]::LoadFrom($path) }
}
$equip=$library.GetType('PetraptorCrew.Equip',$true)
$flags=[Reflection.BindingFlags]'DeclaredOnly,Instance,Static,Public,NonPublic'
$nightFloor=$equip.GetField('NightVisionFloor',$static).GetRawConstantValue()
$raiseNight=$equip.GetMethod('RaiseAmbientFloor',$static)
$removeNight=$equip.GetMethod('RemoveNightVisionFloor',$static)
$darkNight=$raiseNight.Invoke($null,@([Microsoft.Xna.Framework.Color]::Black))
$litNight=$raiseNight.Invoke($null,@([Microsoft.Xna.Framework.Color]::new(140,110,90,255)))
Test-EquipInvariant ($nightFloor -eq 89 -and $darkNight.R -eq 89 -and $darkNight.G -eq 89 -and $darkNight.B -eq 89) 'Night vision minimum is 35% for dark pixels'
Test-EquipInvariant ($litNight.R -eq 140 -and $litNight.G -eq 110 -and $litNight.B -eq 90) 'Night vision preserves brighter ambient light'
$restored=$removeNight.Invoke($null,@([Microsoft.Xna.Framework.Color]::new(121,159,199,255),[Microsoft.Xna.Framework.Color]::new(69,89,99,255)))
Test-EquipInvariant ($restored.R -eq 52 -and $restored.G -eq 70 -and $restored.B -eq 100 -and $restored.R -lt 55) 'Thermal sampling removes visual floor before the original 55 threshold'
'PASS night vision floor, bright-scene preservation and unchanged thermal signal'
# Every mature variant uses the native ragdoll with real leaf shells, no synthetic drawing pass.
$rig=Read-EquipmentXml 'Content/Characters/Mudraptor/Ragdolls/MudraptorDefaultRagdoll.xml'
foreach($id in 2,25,26,27,28){
    $part=$rig.DocumentElement.limb|Where-Object {[int]$_.id -eq $id}
    $joint=$rig.DocumentElement.joint|Where-Object {[int]$_.limb2 -eq $id}
    Test-EquipInvariant ($part.name -match 'Armor$' -and $joint.severanceprobabilitymodifier -eq '1') "Native shell $id"
}
foreach($stage in 'subadult','adult','prime','veteran'){
    $variant=Read-EquipmentXml "Content/ptc_$stage.xml"
    Test-EquipInvariant ($variant.DocumentElement.inherit -eq 'Mudraptor' -and $variant.DocumentElement.ragdoll.scalemultiplier -gt 0) "Native body $stage"
}
Test-EquipInvariant ($null -eq $equip.GetMethod('DrawShell',$static)) 'No synthetic armor sprites'
'PASS 4 growth variants and 5 native joints'

$targets=@{
    BeforeDeath='Character.Kill'; DropOnDeath='Character.Kill'; MouthHud='Items.Components.ItemComponent.get_DrawHudWhenEquipped'
    CheckSlot='CharacterInventory.CanBePutInSlot'; CheckPrefab='CharacterInventory.CanBePutInSlot'
    BeforeIndexed='CharacterInventory.TryPutItem'; BeforeSlots='CharacterInventory.TryPutItem'
    BeforeAuto='CharacterInventory.TryPutItemWithAutoEquipCheck'; CheckContainer='ItemInventory.CanBePutInSlot'
    CheckHover='Inventory.IsInventoryHoverAvailable'; UpdateNested='Inventory.UpdateSubInventory'
    PrunePanels='Inventory.UpdateDragging'; DrawNested='Inventory.DrawSubInventory'; ExtendHover='Inventory.GetSubInventoryHoverArea'
    PropulsionAim='Character.IsKeyDown'; BeginSkin='Limb.Draw'; DrawMounts='Limb.Draw'; ModifySpeed='AnimController.GetCurrentSpeed'
    VisibleSlot='CharacterInventory.HideSlot'; Arrange='CharacterInventory.CreateSlots','CharacterInventory.Update'
    SlotLabels='CharacterInventory.DrawOwn'
}
$checked=0
foreach ($name in $targets.Keys) {
    $hook=$equip.GetMethod($name,$static)
    foreach ($target in $targets[$name]) {
        $last=$target.LastIndexOf('.')
        $owner=[Barotrauma.Character].Assembly.GetType('Barotrauma.'+$target.Substring(0,$last),$true)
        $found=0
        foreach ($original in $owner.GetMethods($flags)) {
            if ($original.Name -cne $target.Substring($last+1)) { continue }
            $arguments=@{__instance=$owner; __result=$original.ReturnType; __state=[bool]}
            if ($target -eq 'Limb.Draw') { $arguments.__state=$skinState }
            foreach ($p in $original.GetParameters()) { $arguments[$p.Name]=$p.ParameterType }
            foreach ($field in $owner.GetFields($flags)) { $arguments['___'+$field.Name]=$field.FieldType }
            $matchesHook=$true
            foreach ($p in $hook.GetParameters()) {
                $type=$p.ParameterType
                if ($type.IsByRef) { $type=$type.GetElementType() }
                if ($arguments[$p.Name] -ne $type) { $matchesHook=$false; break }
            }
            if ($matchesHook) { ++$found }
        }
        Test-EquipInvariant ($found -eq 1) "Hook $name -> $target matched $found targets"
        ++$checked
    }
}
$null=[Barotrauma.CharacterInventory].GetMethod('PutItem',$flags).CreateDelegate($equip.GetNestedType('Insert',[Reflection.BindingFlags]'NonPublic'))
$engine=[Barotrauma.Items.Components.ItemComponent].Assembly
$modes=$engine.GetType('Barotrauma.Items.Components.Sonar',$true).GetProperty('CurrentMode').PropertyType.GetEnumNames()
Test-EquipInvariant ($modes -contains 'Active' -and $modes -contains 'Passive') 'Sonar modes'
$null=$engine.GetType('Barotrauma.Items.Components.Propulsion',$true)
"PASS $checked patch signatures, PutItem delegate, sonar modes and propulsion type"
(Get-FileHash -LiteralPath $assemblyPath).Hash

# Validate the live XML values used by the client, rather than inferring devices from their names.
$tools = Read-EquipmentXml 'Content/Items/Tools/tools.xml'
$diving = Read-EquipmentXml 'Content/Items/Diving/divinggear.xml'
$lamp = $tools.SelectSingleNode('/Items/Item[@identifier="flashlight"]')
$sensor = $tools.SelectSingleNode('/Items/Item[@identifier="handheldsonar"]')
$motor = $diving.SelectSingleNode('/Items/Item[@identifier="underwaterscooter"]')
$prop = $motor.Propulsion
Test-EquipInvariant ($prop.usablein -eq 'water' -and [float]$prop.force -eq 150 -and $prop.sound.loop -eq 'true' -and
    $prop.sound.type -eq 'OnUse' -and [float]$prop.sound.range -gt 0 -and [float]$motor.AiTarget.soundrange -gt 0) 'Scooter use/sound contract'
Test-EquipInvariant ($prop.StatusEffect.type -eq 'OnUse' -and [float]$prop.StatusEffect.Condition -eq [float](-.2) -and
    $prop.RequiredItems.items -eq 'mobilebattery') 'Scooter battery contract'
Test-EquipInvariant ($lamp.Holdable.StatusEffect.type -contains 'OnActive' -and $lamp.Holdable.LightComponent.Count -eq 2) 'Lamp activation'
Test-EquipInvariant ($sensor.Sonar.GuiFrame -and [float]$sensor.Sonar.range -eq 6000 -and $sensor.Sonar.detectsubmarinewalls -eq 'true' -and
    $sensor.Sonar.StatusEffect[0].type -eq 'OnUse' -and $sensor.Sonar.StatusEffect[0].disabledeltatime -eq 'true') 'Handheld sonar panel and per-ping drain'
$standard = $engine.GetType('Barotrauma.Items.Components.Sonar').GetField('DefaultSonarRange',$flags).GetRawConstantValue()
Test-EquipInvariant ($standard -eq 10000 -and [Math]::Abs([Barotrauma.Physics]::DisplayToRealWorldRatio * $standard - 100) -lt .01) 'Default sonar radius'
$rules = $library.GetType('PetraptorCrew.AcousticRules',$true)
$range = $rules.GetMethod('Range',$static)
$reaches = $rules.GetMethod('Reaches',$static)
$worldCue = $rules.GetMethod('WorldCue',$static)
$splash = $rules.GetMethod('SplashGain',$static)
foreach ($wet in $true,$false) {
    foreach ($own in $true,$false) {
        $value = $splash.Invoke($null,@([float]0.75,$own,$wet))
        $expected = if ($wet -and $own) {0.45} else {0.75}
        Test-EquipInvariant ([Math]::Abs($value-$expected) -lt 0.0001) "Splash ownership: water=$wet own=$own"
    }
}
foreach ($wet in $true,$false) {
    foreach ($partner in $true,$false) {
        $radius = $range.Invoke($null,@([float]500,$partner,$wet))
        $expected = if (!$partner) {500} elseif ($wet) {2500} else {5000}
        Test-EquipInvariant ($radius -eq $expected) "Listener radius: water=$wet partner=$partner"
        Test-EquipInvariant ($reaches.Invoke($null,@([float]($radius*$radius),$radius))) 'Inclusive acoustic radius'
        Test-EquipInvariant (!$reaches.Invoke($null,@([float](($radius+1)*($radius+1)),$radius))) 'Outside radius'
    }
}
foreach ($invalid in 0,-1,[float]::NaN,[float]::PositiveInfinity) {
    Test-EquipInvariant (!$reaches.Invoke($null,@([float]10,[float]$invalid))) 'Silent/invalid source'
}
foreach ($tag in 'music','ambient','flow','hull','waterambiencemoving','uisound','firemedium') {
    Test-EquipInvariant (!$worldCue.Invoke($null,@($tag,$false))) "Background cue: $tag"
}
Test-EquipInvariant ($worldCue.Invoke($null,@('sound',$false)) -and !$worldCue.Invoke($null,@('music',$true))) 'Positional cue gate'
Test-EquipInvariant ($range.Invoke($null,@([float][Barotrauma.Networking.ChatMessage]::SpeakRange,$true,$false)) -eq 22000) 'Single-player speech radius'
foreach($n in 0..7) {
    $field = @('Sense','Home','Lamp','Ping','Roar','Drive','Orders','FreeCall')[$n]
    Test-EquipInvariant ($equip.GetField($field,$static).GetRawConstantValue() -eq $n) "Control binding $field"
}
Test-EquipInvariant ($equip.GetField('hearingStatus',$static).FieldType -eq [Barotrauma.GUITextBlock]) 'Hearing is read-only'
$labBone = (Read-EquipmentXml 'Content/Items/CreatureLoot/creatureloot.xml').SelectSingleNode('/Items/Item[@identifier="molochbone"]')
$labCopper = $materials.SelectSingleNode('/Items/Item[@identifier="copper"]')
Test-EquipInvariant ($labBone.Body -and [float]$labBone.sonarsize -gt 0 -and $labCopper.Body -and [float]$labCopper.sonarsize -eq 0) 'Echo fixture, quiet copper control'
'PASS native device activation, acoustic ranges, silent cases, background exclusions, read-only hearing and control indices'

# The test uses a standalone Farseer world, not GameMain or a campaign. Exercise native
# ApplyForce/ApplyWaterForces on a real capsule; reproduce only the cruise Lerp from UpdateSineAnim.
$force = $library.GetType('PetraptorCrew.GearMovement').GetMethod('ScooterForce',$static)
function Measure-Cruise([float]$height,[float]$radius,[float]$inputSpeed,[float]$rating) {
    $zero = [Microsoft.Xna.Framework.Vector2]::Zero
    $world = [FarseerPhysics.Dynamics.World]::new([Microsoft.Xna.Framework.Vector2]::new(0,-9.6))
    $body = $world.CreateCapsule($height,$radius,10,$zero,0,[FarseerPhysics.BodyType]::Dynamic,
        [FarseerPhysics.Dynamics.Category]::Cat2,[FarseerPhysics.Dynamics.Category]::None,$false)
    $native = [Runtime.CompilerServices.RuntimeHelpers]::GetUninitializedObject([Barotrauma.PhysicsBody])
    foreach ($k in 'Height','Radius','FarseerBody') {
        $value = @{Height=$height;Radius=$radius;FarseerBody=$body}[$k]
        [Barotrauma.PhysicsBody].GetField("<$k>k__BackingField",$flags).SetValue($native,$value)
    }
    $push = $force.Invoke($null,@($inputSpeed,$native.Mass,$height,$radius,$rating))
    $thrust = [Microsoft.Xna.Framework.Vector2]::new($push,0)
    $target = [Microsoft.Xna.Framework.Vector2]::new($inputSpeed,0)
    for ($i=0;$i -lt 240;$i++) {
        if ($i -eq 60) { $startX=$body.Position.X }
        if ($rating -gt 0) { $native.ApplyForce($thrust,[float]64) }
        $native.LinearVelocity = [Microsoft.Xna.Framework.Vector2]::Lerp($native.LinearVelocity,$target,.5)
        $native.ApplyWaterForces(1)
        $world.Step([float](1/60))
    }
    [pscustomobject]@{Speed=$body.LinearVelocity.X;Distance=$body.Position.X-$startX;Mass=$native.Mass;Force=$push}
}
foreach ($stage in 'pet','subadult','adult','prime','veteran') {
    if ($stage -eq 'pet') {
        $variant = Read-EquipmentXml 'Content/Characters/Variants/Mudraptor_pet/Mudraptor_pet.xml'
        $shape = Read-EquipmentXml 'Content/Characters/Mudraptor_unarmored/Ragdolls/Mudraptor_unarmoredDefaultRagdoll.xml'
        $swim = Read-EquipmentXml 'Content/Characters/Variants/Mudraptor_pet/Animations/Mudraptor_petSwimFast.xml'
    } else {
        $variant = Read-EquipmentXml "Content/ptc_$stage.xml"
        $shape = $rig
        $swim = Read-EquipmentXml 'Content/Characters/Mudraptor/Animations/MudraptorSwimFast.xml'
    }
    $scale=[float]$variant.DocumentElement.ragdoll.scalemultiplier * [float]$shape.DocumentElement.limbscale / 100
    $height=$scale * [float]$shape.DocumentElement.collider.height
    $radius=$scale * [float]$shape.DocumentElement.collider.radius
    foreach ($bonus in 1,1.55) {
        $v=[float]$swim.DocumentElement.movementspeed * $bonus
        $base=Measure-Cruise $height $radius $v 0
        $fast=Measure-Cruise $height $radius $v $prop.force
        $ratio=$fast.Distance/$base.Distance
        Test-EquipInvariant ($base.Speed -gt 0 -and $base.Force -eq 0 -and $fast.Force -gt 0 -and
            [Math]::Abs($fast.Speed/$base.Speed-1.35) -lt .002 -and [Math]::Abs($ratio-1.35) -lt .002) "Cruise ratio $stage $bonus = $ratio"
        'PASS {0} x{1} mass={2:F3} speed={3:F3}->{4:F3} distance(3s)={5:F3}->{6:F3} ratio={7:F4}' -f $stage,$bonus,$fast.Mass,$base.Speed,$fast.Speed,$base.Distance,$fast.Distance,$ratio
    }
}

# Patch only the in-memory client assembly in the verification process, never the installed files.
$harmony=[HarmonyLib.Harmony]::new('petraptor.equip.offline')
try {
    $equip.GetMethod('Install',$static).Invoke($null,@($harmony))
    $patched=@($harmony.GetPatchedMethods())
    foreach ($target in 'UpdateSineAnim','UpdateSounds','PlaySound','GetGarbleAmount','set_Controlled','DrawMap','RenderLightMap') {
        Test-EquipInvariant ($patched.Name -contains $target) "Missing hook $target"
    }
    $render=[Barotrauma.Lights.LightManager].GetMethod('RenderLightMap')
    $renderPatches=[HarmonyLib.Harmony]::GetPatchInfo($render)
    Test-EquipInvariant (@($renderPatches.Prefixes | Where-Object {$_.owner -eq 'petraptor.equip.offline' -and $_.PatchMethod.Name -eq 'BeginNightVision'}).Count -eq 1) 'Night vision activation prefix'
    Test-EquipInvariant (@($renderPatches.Postfixes | Where-Object {$_.owner -eq 'petraptor.equip.offline' -and $_.PatchMethod.Name -eq 'SampleSenses'}).Count -eq 1) 'Sense sampling after ambient render'
    Test-EquipInvariant (@($renderPatches.Finalizers | Where-Object {$_.owner -eq 'petraptor.equip.offline' -and $_.PatchMethod.Name -eq 'EndNightVision'}).Count -eq 1) 'Ambient restoration finalizer'
    Test-EquipInvariant ($patched.Where({$_.DeclaringType -eq [Barotrauma.Items.Components.ItemComponent] -and $_.Name -eq 'PlaySound'}).Count -eq 2) 'Both item sound overloads'
    "PASS installed $($patched.Count) Equip hooks against native assemblies"
} finally { $harmony.UnpatchSelf() }
Test-EquipInvariant (@($harmony.GetPatchedMethods()).Count -eq 0) 'Equip hooks left installed'
'PASS removed all Equip hooks'
