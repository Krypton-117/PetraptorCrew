#requires -Version 7.0
# rollback.ps1 uses the same preflight, backup and file transaction as installation.
[CmdletBinding(SupportsShouldProcess, DefaultParameterSetName='Install')]
param(
    [Parameter(Mandatory)][ValidateNotNullOrEmpty()][string]$Game,
    [Parameter(Mandatory,ParameterSetName='Install')][ValidateNotNullOrEmpty()][string]$Package,
    [Parameter(Mandatory,ParameterSetName='Restore')][switch]$Restore,
    [Parameter(ParameterSetName='Restore')][ValidateNotNullOrEmpty()][string]$Backup,
    [Parameter(Mandatory,ParameterSetName='Remove')][switch]$Uninstall
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$manifest = 'SHA256SUMS.txt'
$history = '.ptc-backups'
$archiveName = '\A[0-9]{8}T[0-9]{13}Z-[0-9a-f]{32}-([0-9a-f]{64})\.zip\z'
$maxFile = 64MB
$maxRelease = 256MB
$utf8 = [Text.UTF8Encoding]::new($false, $true)

function Assert-PtcStopped {
    # A process in another installation also counts. Never stop processes or change game settings.
    foreach ($process in (Get-Process -ErrorAction Stop)) {
        if ($process.ProcessName -in 'Barotrauma','BarotraumaServer','DedicatedServer') {
            throw "游戏或服务器正在运行，请完全退出后再操作 ($($process.ProcessName))。"
        }
    }
}

function Assert-PtcPlain([string]$Path, [bool]$Directory) {
    $attr = [IO.File]::GetAttributes($Path)
    if ($attr -band [IO.FileAttributes]::ReparsePoint) { throw "拒绝联接点或符号链接 $Path" }
    if ([bool]($attr -band [IO.FileAttributes]::Directory) -ne $Directory) { throw "文件类型不符 $Path" }
}

function Resolve-PtcFolder([string]$Path) {
    # Resolve relative paths against PowerShell's location, not the host's working directory.
    if ($Path -match '(^|[\\/])\.\.([\\/]|$)|^[\\/]|^[A-Za-z]:(?![\\/])' -or
        ($Path -replace '^[A-Za-z]:','') -match ':') { throw "请使用本机目录路径，禁止越界或设备路径 $Path" }
    $full = [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetFullPath($Path, $PWD.ProviderPath))
    if ($full -notmatch '^[a-z]:\\' -or $full.Length -le 3) { throw "请提供本机非根目录 $Path" }
    $current = [IO.Path]::GetPathRoot($full)
    foreach ($segment in $full.Substring($current.Length).Split('\')) {
        if ($segment -match '[. ]$|~[0-9]+($|\.)') { throw "拒绝有歧义的路径 $Path" }
        $current = [IO.Path]::Combine($current, $segment)
        Assert-PtcPlain $current $true
    }
    return $full
}

function Test-PtcExists([string]$Path) {
    try { $null = [IO.File]::GetAttributes($Path); return $true }
    catch [IO.FileNotFoundException], [IO.DirectoryNotFoundException] { return $false }
}

function Assert-PtcName([string]$Name, [bool]$Directory = $false) {
    # A release path is a slash-separated name, never a native file-system path.
    if ($Name -cmatch '\A(?:filelist\.xml|PluginInfo\.xml|PetraptorCrew\.dll|SHA256SUMS\.txt)\z' -and !$Directory) { return }
    if ($Name -cnotmatch '\A(?:Assets|Content|Localization)(?:/|\z)' -or (!$Directory -and !$Name.Contains('/'))) {
        throw "包内路径不在允许范围 $Name"
    }
    foreach ($part in $Name.Split('/')) {
        if (!$part -or $part -ne $part.Trim() -or $part.EndsWith('.') -or
            $part -match '[\x00-\x1f<>:"\\|?*]|~[0-9]+($|\.)|^(CON|CONIN\$|CONOUT\$|PRN|AUX|NUL|COM[1-9¹²³]|LPT[1-9¹²³]) *(\.|$)' -or
            $part -in 'filelist.xml','PluginInfo.xml',$manifest -or $part -match '\.(dll|exe)$') {
            throw "拒绝不安全或重复的包内路径 $Name"
        }
    }
}

function Get-PtcHash([byte[]]$Bytes) {
    $sha = [Security.Cryptography.SHA256]::Create()
    try { return [BitConverter]::ToString($sha.ComputeHash($Bytes)).Replace('-','').ToLowerInvariant() }
    finally { $sha.Dispose() }
}

function Read-PtcXml([byte[]]$Bytes) {
    $settings = [Xml.XmlReaderSettings]::new()
    $settings.DtdProcessing = [Xml.DtdProcessing]::Prohibit
    $settings.XmlResolver = $null
    $stream = [IO.MemoryStream]::new($Bytes, $false)
    try {
        $reader = [Xml.XmlReader]::Create($stream, $settings)
        try {
            $xml = [Xml.XmlDocument]::new()
            $xml.XmlResolver = $null
            $xml.Load($reader)
            return $xml
        } finally { $reader.Dispose() }
    } finally { $stream.Dispose() }
}

function Assert-PtcAssembly([byte[]]$Bytes, [version]$GameVersion) {
    # PEReader inspects metadata without loading or executing the supplied assembly.
    $stream = [IO.MemoryStream]::new($Bytes, $false)
    try {
        $pe = [System.Reflection.PortableExecutable.PEReader]::new($stream)
        try {
            $meta = [System.Reflection.Metadata.PEReaderExtensions]::GetMetadataReader($pe)
            if (!$meta.IsAssembly -or $meta.GetString($meta.GetAssemblyDefinition().Name) -cne 'PetraptorCrew') {
                throw 'DLL 的程序集名称不符。'
            }
            $gameReference = $false
            foreach ($assembly in $meta.AssemblyReferences) {
                $reference = $meta.GetAssemblyReference($assembly)
                if ($meta.GetString($reference.Name) -ceq 'Barotrauma' -and $reference.Version -eq $GameVersion) {
                    $gameReference = $true
                }
            }
            if (!$gameReference) { throw "DLL 未引用包声明的 Barotrauma $GameVersion。" }
            $entry = $false
            foreach ($handle in $meta.TypeDefinitions) {
                $type = $meta.GetTypeDefinition($handle)
                $ns = $meta.GetString($type.Namespace)
                $typeName = $meta.GetString($type.Name)
                if ($typeName -eq 'Lab' -or $ns -match '(^|\.)Lab($|\.)') { throw '拒绝 Lab 测试版 DLL。' }
                if ($ns -cne 'PetraptorCrew') { continue }
                if ($typeName -ceq 'Tether') {
                    foreach ($method in $type.GetMethods()) {
                        if ($meta.GetString($meta.GetMethodDefinition($method).Name) -ceq 'Probe') { throw '拒绝 Lab 或模块测试探针。' }
                    }
                }
                if ($typeName -cne 'CrewPlugin') { continue }
                foreach ($impl in $type.GetInterfaceImplementations()) {
                    $iface = $meta.GetInterfaceImplementation($impl).Interface
                    if ($iface.Kind -ne [System.Reflection.Metadata.HandleKind]::TypeReference) { continue }
                    $ref = $meta.GetTypeReference([System.Reflection.Metadata.TypeReferenceHandle]$iface)
                    if ($meta.GetString($ref.Namespace) -ceq 'Barotrauma.Plugins' -and
                        $meta.GetString($ref.Name) -ceq 'IBarotraumaPlugin') { $entry = $true }
                }
            }
            if (!$entry) { throw 'DLL 缺少 PetraptorCrew.CrewPlugin 插件入口。' }
        } finally { $pe.Dispose() }
    } finally { $stream.Dispose() }
}

function Assert-PtcRelease($Files, [switch]$RequireTargetVersion) {
    foreach ($required in $manifest,'filelist.xml','PluginInfo.xml','PetraptorCrew.dll') {
        if (!$Files.ContainsKey($required)) { throw "缺少本模组文件 $required，拒绝覆盖。" }
    }
    $text = $utf8.GetString($Files[$manifest]) -creplace '^\uFEFF',''
    $seen = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    $exact = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    foreach ($key in $Files.Keys) { $null = $exact.Add($key) }
    foreach ($line in (($text -creplace '\r?\n\z','') -csplit '\r?\n')) {
        if ($line -cnotmatch '\A([0-9a-fA-F]{64})  ([^\r\n]+)\z') { throw 'SHA256SUMS.txt 格式错误。' }
        $digest = $Matches[1]
        $name = $Matches[2]
        Assert-PtcName $name
        if ($name -eq $manifest -or !$seen.Add($name)) { throw "校验清单自引用或重复 $name" }
        if (!$exact.Contains($name)) { throw "清单引用的文件缺失或大小写不符 $name" }
        if ((Get-PtcHash $Files[$name]) -ne $digest) { throw "SHA256 不符 $name" }
    }
    if ($seen.Count + 1 -ne $Files.Count) { throw '包中有清单未列出的文件。' }
    $xml = Read-PtcXml $Files['filelist.xml']
    $root = $xml.DocumentElement
    $gameVersion = $null
    try { $gameVersion = [version]$root.GetAttribute('gameversion') } catch { }
    if ($root.get_Name() -cne 'contentpackage' -or $root.GetAttribute('name') -cnotin 'Petraptor Crew | 迅猛龙船员','Petraptor Crew' -or
        $root.GetAttribute('corepackage') -ne 'false' -or
        $root.SelectNodes('PluginInfo').Count -ne 1 -or $root.SelectSingleNode('PluginInfo').GetAttribute('file') -cne '%ModDir%/PluginInfo.xml') {
        throw '无法确认是适用本游戏版本的 Petraptor Crew 包。'
    }
    if ($null -eq $gameVersion -or $gameVersion.Major -ne 1 -or $gameVersion.Minor -ne 15 -or $gameVersion -lt [version]'1.15.38.1') {
        throw 'Petraptor Crew 仅支持 Barotrauma 1.15.38.1 及之后的 1.15 热更新。'
    }
    if ($RequireTargetVersion -and $gameVersion -ne $script:TargetGameVersion) {
        throw "安装包目标版本 $gameVersion 与当前游戏版本 $script:TargetGameVersion 不符。"
    }
    foreach ($child in $root.SelectNodes('*')) {
        $path = $child.GetAttribute('file')
        if (!$path.StartsWith('%ModDir%/', [StringComparison]::Ordinal) -or !$exact.Contains($path.Substring(9))) {
            throw "filelist.xml 引用缺失或越界 $path"
        }
    }
    $info = (Read-PtcXml $Files['PluginInfo.xml']).DocumentElement
    $main = $info.SelectSingleNode('MainAssemblyInfo')
    if ($info.get_Name() -cne 'PluginInfos' -or $info.SelectNodes('*').Count -ne 1 -or $null -eq $main -or
        $main.GetAttribute('assemblypath') -cne '%ModDir%/PetraptorCrew.dll' -or
        $main.GetAttribute('platforms') -ne 'Windows' -or $main.GetAttribute('targets') -ne 'Client') {
        throw 'PluginInfo.xml 的插件路径、平台或目标不符。'
    }
    Assert-PtcAssembly $Files['PetraptorCrew.dll'] $gameVersion
}

function New-PtcFiles {
    return [Collections.Generic.Dictionary[string,byte[]]]::new([StringComparer]::OrdinalIgnoreCase)
}

function Read-PtcTree([string]$Base, [bool]$Installed) {
    $files = New-PtcFiles
    $archives = [Collections.Generic.List[string]]::new()
    $pending = [Collections.Generic.Stack[string]]::new()
    $pending.Push($Base)
    $total = 0L
    while ($pending.Count) {
        $folder = $pending.Pop()
        Assert-PtcPlain $folder $true
        foreach ($entry in [IO.DirectoryInfo]::new($folder).EnumerateFileSystemInfos()) {
            $relative = [IO.Path]::GetRelativePath($Base, $entry.FullName).Replace('\','/')
            $dir = $entry -is [IO.DirectoryInfo]
            Assert-PtcPlain $entry.FullName $dir
            if ($Installed -and $relative -ceq $history -and $dir) {
                foreach ($zip in $entry.EnumerateFileSystemInfos()) {
                    Assert-PtcPlain $zip.FullName $false
                    if ($zip.Name -cnotmatch $archiveName) { throw "未知备份条目 $($zip.Name)" }
                    $archives.Add($zip.Name)
                }
                continue
            }
            Assert-PtcName $relative $dir
            if ($dir) { $pending.Push($entry.FullName); continue }
            $total += $entry.Length
            if ($total -gt $maxRelease -or $entry.Length -gt $maxFile -or $files.Count -ge 4096) { throw '包大小超出限制。' }
            $files.Add($relative, [IO.File]::ReadAllBytes($entry.FullName))
        }
    }
    if ($files.Count -or !$Installed -or !$archives.Count) {
        if ($Installed) { Assert-PtcRelease $files }
        else { Assert-PtcRelease $files -RequireTargetVersion }
    }
    $archives.Sort([StringComparer]::Ordinal)
    return [pscustomobject]@{Files=$files; Archives=$archives}
}

function Read-PtcBackup([string]$Name) {
    if ($Name -cnotmatch $archiveName) { throw '备份名必须为脚本生成的 ZIP 文件名。' }
    $hash = $Matches[1]
    $path = [IO.Path]::Combine($backupRoot, $Name)
    Assert-PtcPlain $backupRoot $true
    Assert-PtcPlain $path $false
    if ([IO.FileInfo]::new($path).Length -gt ($maxRelease + 16MB)) { throw '备份大小异常。' }
    $bytes = [IO.File]::ReadAllBytes($path)
    if ((Get-PtcHash $bytes) -cne $hash) { throw "备份 ZIP 哈希不符 $Name" }
    $files = New-PtcFiles
    $total = 0L
    $stream = [IO.MemoryStream]::new($bytes, $false)
    try {
        $zip = [IO.Compression.ZipArchive]::new($stream, [IO.Compression.ZipArchiveMode]::Read, $true, $utf8)
        try {
            foreach ($entry in $zip.Entries) {
                Assert-PtcName $entry.FullName
                $total += $entry.Length
                if ($total -gt $maxRelease -or $entry.Length -gt $maxFile -or $files.Count -ge 4096) { throw '备份展开大小超出限制。' }
                # No ExtractToDirectory. Read bounded byte arrays, never restore entry attributes or links.
                $data = [byte[]]::new($entry.Length)
                $inputStream = $entry.Open()
                try {
                    $offset = 0
                    while ($offset -lt $data.Length) {
                        $n = $inputStream.Read($data, $offset, $data.Length - $offset)
                        if (!$n) { throw '备份文件被截断。' }
                        $offset += $n
                    }
                    if ($inputStream.ReadByte() -ne -1) { throw '备份条目长度不符。' }
                } finally { $inputStream.Dispose() }
                $files.Add($entry.FullName, $data)
            }
        } finally { $zip.Dispose() }
    } finally { $stream.Dispose() }
    Assert-PtcRelease $files
    return $files
}

function Write-PtcNewFile([string]$Path, [byte[]]$Bytes) {
    $outputStream = [IO.File]::Open($Path, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::None)
    try {
        $outputStream.Write($Bytes, 0, $Bytes.Length)
        $outputStream.Flush($true)
    } finally { $outputStream.Dispose() }
}

function Save-PtcBackup($Files) {
    $stream = [IO.MemoryStream]::new()
    try {
        $zip = [IO.Compression.ZipArchive]::new($stream, [IO.Compression.ZipArchiveMode]::Create, $true, $utf8)
        try {
            foreach ($name in $Files.Keys) {
                $entry = $zip.CreateEntry($name)
                $writer = $entry.Open()
                try { $writer.Write($Files[$name], 0, $Files[$name].Length) }
                finally { $writer.Dispose() }
            }
        } finally { $zip.Dispose() }
        $bytes = $stream.ToArray()
    } finally { $stream.Dispose() }
    $tag = [datetime]::UtcNow.ToString('yyyyMMddTHHmmssfffffffZ', [Globalization.CultureInfo]::InvariantCulture)
    $name = "$tag-$([guid]::NewGuid().ToString('N'))-$(Get-PtcHash $bytes).zip"
    if (!(Test-PtcExists $backupRoot)) { $null = [IO.Directory]::CreateDirectory($backupRoot) }
    Assert-PtcPlain $backupRoot $true
    $path = [IO.Path]::Combine($backupRoot, $name)
    $temp = [IO.Path]::Combine($work, 'backup.tmp')
    Write-PtcNewFile $temp $bytes
    [IO.File]::Move($temp, $path)
    $check = Read-PtcBackup $name
    if ((Get-PtcHash $check[$manifest]) -cne (Get-PtcHash $Files[$manifest])) { throw '备份未能完整读回。' }
    return $name
}

# Validate each existing component again before publishing a file. Never overwrite a
# destination in place, including files which might have other hard links.
function Get-PtcTarget([string]$Name, [bool]$CreateParents) {
    Assert-PtcName $Name
    Assert-PtcPlain $mods $true
    Assert-PtcPlain $target $true
    $parts = $Name.Split('/')
    $parent = $target
    for ($i = 0; $i -lt $parts.Length - 1; $i++) {
        $parent = [IO.Path]::Combine($parent, $parts[$i])
        if ($CreateParents -and !(Test-PtcExists $parent)) { $null = [IO.Directory]::CreateDirectory($parent) }
        Assert-PtcPlain $parent $true
    }
    $path = [IO.Path]::GetFullPath([IO.Path]::Combine($parent, $parts[-1]))
    if (!$path.StartsWith($target + '\', [StringComparison]::OrdinalIgnoreCase)) { throw "目标路径越界 $Name" }
    return $path
}

function Remove-PtcEmptyParents($Names) {
    foreach ($name in $Names) {
        Assert-PtcName $name
        $folder = [IO.Path]::GetDirectoryName([IO.Path]::Combine($target, $name))
        while ($folder.StartsWith($target + '\', [StringComparison]::OrdinalIgnoreCase)) {
            if (!(Test-PtcExists $folder)) { break }
            Assert-PtcPlain $folder $true
            if ([IO.Directory]::GetFileSystemEntries($folder).Length) { break }
            [IO.Directory]::Delete($folder, $false)
            $folder = [IO.Path]::GetDirectoryName($folder)
        }
    }
}

function Set-PtcRelease($Before, $After) {
    $saved = $null
    $oldPaths = @{}
    $newPaths = @{}
    $put = [Collections.Generic.List[string]]::new()
    $taken = [Collections.Generic.List[string]]::new()
    $keepWork = $false
    $work = [IO.Path]::Combine($target, '.ptc-work-' + [guid]::NewGuid().ToString('N'))
    if (Test-PtcExists $work) { throw '临时工作目录已存在。' }
    $null = [IO.Directory]::CreateDirectory($work)
    Assert-PtcPlain $work $true
    try {
        # Both staging and undo use flat opaque names. No duplicate filelist.xml is exposed.
        foreach ($name in $After.Keys) {
            $path = [IO.Path]::Combine($work, "new-$($newPaths.Count).bin")
            $newPaths[$name] = $path
            Write-PtcNewFile $path $After[$name]
        }
        if ($Before.Count) { $saved = Save-PtcBackup $Before }
        Assert-PtcStopped
        try {
            if ($Before.Count) {
                $removeOrder = @('filelist.xml') + @($Before.Keys | Where-Object { $_ -cne 'filelist.xml' })
                foreach ($name in $removeOrder) {
                    $from = Get-PtcTarget $name $false
                    Assert-PtcPlain $from $false
                    if ((Get-PtcHash ([IO.File]::ReadAllBytes($from))) -cne (Get-PtcHash $Before[$name])) { throw "升级期间文件已改变 $name" }
                    $oldPaths[$name] = [IO.Path]::Combine($work, "old-$($taken.Count).bin")
                    [IO.File]::Move($from, $oldPaths[$name])
                    $taken.Add($name)
                }
                Remove-PtcEmptyParents $taken
            }
            if ($After.Count) {
                $publishOrder = @($After.Keys | Where-Object { $_ -cne 'filelist.xml' }) + @('filelist.xml')
                foreach ($name in $publishOrder) {
                    $dest = Get-PtcTarget $name $true
                    [IO.File]::Move($newPaths[$name], $dest)
                    $put.Add($name)
                    if ((Get-PtcHash ([IO.File]::ReadAllBytes($dest))) -cne (Get-PtcHash $After[$name])) { throw "写入后校验失败 $name" }
                }
            }
        } catch {
            $originalError = $_
            try {
                $put.Reverse()
                foreach ($name in $put) {
                    $dest = Get-PtcTarget $name $false
                    Assert-PtcPlain $dest $false
                    [IO.File]::Move($dest, $newPaths[$name])
                }
                Remove-PtcEmptyParents $put
                $taken.Reverse()
                foreach ($name in $taken) {
                    $dest = Get-PtcTarget $name $true
                    [IO.File]::Move($oldPaths[$name], $dest)
                }
            } catch {
                $keepWork = $true
                throw "自动恢复失败。请保持游戏关闭并保留 $work 和 $backupRoot 。$originalError / $_"
            }
            throw $originalError
        }
    } finally {
        if (!$keepWork) {
            Assert-PtcPlain $work $true
            foreach ($file in $newPaths.Values + $oldPaths.Values + @([IO.Path]::Combine($work,'backup.tmp'))) {
                if (Test-PtcExists $file) {
                    Assert-PtcPlain $file $false
                    [IO.File]::Delete($file)
                }
            }
            [IO.Directory]::Delete($work, $false)
        }
    }
    return $saved
}

if (!$IsWindows) { throw '本包仅适用于 Windows 客户端。' }
if (($PSCmdlet.ParameterSetName -eq 'Remove' -and !$Uninstall) -or
    ($PSCmdlet.ParameterSetName -eq 'Restore' -and !$Restore)) { throw '操作参数无效。' }
$mutex = [Threading.Mutex]::new($false, 'Local\PetraptorCrew.Install')
$locked = $false
try {
    try { $locked = $mutex.WaitOne(0) } catch [Threading.AbandonedMutexException] { $locked = $true }
    if (!$locked) { throw '另一次安装或回滚尚未完成。' }
    Assert-PtcStopped
    $gameRoot = Resolve-PtcFolder $Game
    Assert-PtcPlain ([IO.Path]::Combine($gameRoot, 'Barotrauma.exe')) $false
    $script:TargetGameVersion = [Reflection.AssemblyName]::GetAssemblyName([IO.Path]::Combine($gameRoot, 'Barotrauma.dll')).Version
    if ($script:TargetGameVersion.Major -ne 1 -or $script:TargetGameVersion.Minor -ne 15 -or $script:TargetGameVersion -lt [version]'1.15.38.1') {
        throw "不支持此游戏版本 $($script:TargetGameVersion)。"
    }
    $mods = [IO.Path]::Combine($gameRoot, 'LocalMods')
    Assert-PtcPlain $mods $true
    $target = [IO.Path]::Combine($mods, 'PetraptorCrew')
    $backupRoot = [IO.Path]::Combine($target, $history)
    $exists = Test-PtcExists $target
    $before = New-PtcFiles
    $after = New-PtcFiles
    $selected = $null
    if ($exists) {
        $installed = Read-PtcTree $target $true
        $before = $installed.Files
        # After removal only the ZIPs establish ownership. An explicit restore validates
        # the selected archive, even if a newer one has become unreadable.
        if (!$before.Count -and !$Restore) { $null = Read-PtcBackup $installed.Archives[-1] }
    }
    if ($Uninstall) {
        if (!$before.Count) { throw '没有可撤下的已安装版本。' }
        $action = 'Uninstall'
    } elseif ($Restore) {
        if (!$exists -or !$installed.Archives.Count) { throw '没有可回滚的备份。首次安装后可用 -Uninstall 备份并撤下。' }
        $selected = if ($Backup) { $Backup } else { $installed.Archives[-1] }
        if (!$installed.Archives.Contains($selected)) { throw '备份名必须是当前模组备份目录内的完整 ZIP 文件名。' }
        $after = Read-PtcBackup $selected
        Assert-PtcRelease $after -RequireTargetVersion
        $action = 'Rollback'
    } else {
        $source = Resolve-PtcFolder $Package
        if (($source + '\').StartsWith($target + '\',[StringComparison]::OrdinalIgnoreCase) -or
            ($target + '\').StartsWith($source + '\',[StringComparison]::OrdinalIgnoreCase)) { throw '安装包与目标目录不得重叠。' }
        $after = (Read-PtcTree $source $false).Files
        $action = if ($before.Count) { 'Upgrade' } else { 'Install' }
    }
    $saved = $null
    if ($after.Count -and $before.Count -and (Get-PtcHash $after[$manifest]) -ceq (Get-PtcHash $before[$manifest])) {
        $action = 'Unchanged'
    } else {
        if (!$PSCmdlet.ShouldProcess($target, "$action $selected".Trim())) { return }
        Assert-PtcStopped
        $null = Resolve-PtcFolder $mods
        if (!$exists) {
            if (Test-PtcExists $target) { throw '目标目录在检查后已改变。' }
            $null = [IO.Directory]::CreateDirectory($target)
        }
        Assert-PtcPlain $target $true
        try { $saved = Set-PtcRelease $before $after }
        catch {
            if (!$exists -and ![IO.Directory]::GetFileSystemEntries($target).Length) { [IO.Directory]::Delete($target, $false) }
            throw
        }
    }
    [pscustomobject]@{Action=$action; Target=$target; Files=$after.Count; Backup=$saved; RestoredFrom=$selected}
} finally {
    if ($locked) { $mutex.ReleaseMutex() }
    $mutex.Dispose()
}
