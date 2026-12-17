param([Parameter(Mandatory)][string]$Game,[string]$Module='', [string]$Output='',[switch]$Rules,[switch]$ContactProbe)
$ErrorActionPreference='Stop'
$root=(Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$gameDll=Join-Path $Game 'Barotrauma.dll'
$gameVersion=[Reflection.AssemblyName]::GetAssemblyName($gameDll).Version
if($gameVersion.Major -ne 1 -or $gameVersion.Minor -ne 15 -or $gameVersion -lt [version]'1.15.38.1'){throw "Unsupported Barotrauma version $gameVersion; expected 1.15.38.1 or a later 1.15 hotfix"}
$metadata=Get-Content -LiteralPath "$root\src\Metadata.cs" -Raw
$declaredVersion=[regex]::Match($metadata,'AssemblyMetadata\("GameVersion",\s*"([^"]+)"\)').Groups[1].Value
$package=[xml](Get-Content -LiteralPath "$root\filelist.xml" -Raw)
if($declaredVersion -cne $gameVersion.ToString() -or $package.contentpackage.gameversion -cne $gameVersion.ToString()) { throw "Build metadata must target installed Barotrauma $gameVersion" }
$compiler=Get-ChildItem -Path "$env:ProgramFiles\dotnet\sdk\*\Roslyn\bincore\csc.dll" |Sort-Object FullName -Descending|Select-Object -First 1
if(!$compiler){throw 'Install a .NET SDK supporting C# 10'}
$target=if($Module){$Module}else{'PetraptorCrew'}
if(!$Output){$Output=Join-Path $root "obj\$target.dll"}
if(![IO.Path]::IsPathRooted($Output)){$Output=Join-Path $PWD.Path $Output}
[IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName([IO.Path]::GetFullPath($Output)))|Out-Null
$refs=Get-ChildItem -LiteralPath $Game -Filter '*.dll'|Where-Object {$_.Name -match '^(System\..+|Barotrauma(Core)?|0Harmony|Farseer\.NetStandard|MonoGame\.Framework\.Windows\.NetStandard|netstandard|mscorlib|Lidgren\.NetStandard|XNATypes|Microsoft\.CSharp|Facepunch\.Steamworks\.Win64)\.dll$' -and $_.Name -notlike '*.Native.dll'} | ForEach-Object {"/r:$($_.FullName)"}
$extra=@();if($Module){$extra+='/define:MODULE_TEST'; $files=@("$root\src\Contract.cs","$root\src\MemberSchema.cs","$root\src\Calls.cs","$root\src\Acquisition.cs")+@(Get-ChildItem -LiteralPath "$root\src\$Module" -Filter '*.cs' -Recurse -File|ForEach-Object FullName)}else{$files=@(Get-ChildItem -LiteralPath "$root\src" -Filter '*.cs' -Recurse -File|ForEach-Object FullName)}
# Rescue and the tether share the real cross-submarine obstruction check.
if($Module -eq 'Actions'){
    $files+=@(Get-ChildItem -LiteralPath "$root\src\Tether" -Filter '*.cs' -Recurse -File | ForEach-Object FullName)
}
if($Rules){$extra+='/define:MODULE_TEST'; $files=@('src\Contract.cs','src\MemberSchema.cs','src\SpawnBinding.cs','src\Combat\Rules.cs','src\Tether\TetherRules.cs','src\Equip\GearMovement.cs','tests\RuleTests.cs') | ForEach-Object {Join-Path $root $_}; $Output="$root\obj\RuleTests.dll"}
if($ContactProbe){
 if($Module -or $Rules){throw 'Contact probe is a standalone test'}
 $files=@("$root\tests\ContactProbe.cs","$root\tests\ShellProbe.cs","$root\tests\PortraitProbe.cs");$Output="$root\obj\ContactProbe.dll"
}
& dotnet $compiler.FullName /nologo /noconfig /nostdlib+ /target:library "/resource:$root\Content\Acquisition.xml,PetraptorCrew.Acquisition.xml" /optimize+ /deterministic+ /langversion:10 /utf8output /nullable:disable "/out:$Output" @extra @refs @files
if($LASTEXITCODE -ne 0){throw "Compile failure $target"};Get-FileHash -LiteralPath $Output |Format-List Path,Hash
