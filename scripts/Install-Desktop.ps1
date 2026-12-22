param([string]$Publication = $PSScriptRoot, [switch]$ReplaceExisting)
$ErrorActionPreference = 'Stop'
if (![Environment]::Is64BitOperatingSystem -or ![Environment]::Is64BitProcess -or [Environment]::OSVersion.Version.Build -lt 19041) {
    throw 'Use Windows 10 (2004 ou posterior) ou Windows 11 x64 e PowerShell de 64 bits.'
}
$sourcePath = (Resolve-Path -LiteralPath $Publication).ProviderPath
if ($sourcePath.StartsWith('\\',[StringComparison]::Ordinal)) { throw 'Selecione uma publicação em disco local.' }
$manifestPath = Join-Path $sourcePath 'build-manifest.json'
$manifestHash = (Get-FileHash -LiteralPath $manifestPath -Algorithm SHA256).Hash

# Elevate a snapshot of the installer and the expected checksum. The elevated process copies data only.
$installer = {
    param([string]$Source, [string]$ManifestHash, [bool]$Replace)
    $ErrorActionPreference = 'Stop'
    [Environment]::SetEnvironmentVariable('PSModulePath',[IO.Path]::Combine($PSHOME,'Modules'),'Process')

    function Require-Directory($Path) {
        $item = Get-Item -LiteralPath $Path -Force
        if (!$item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw "Diretório inválido: $Path"
        }
    }
    function New-ProtectedAcl {
        $security = New-Object Security.AccessControl.DirectorySecurity
        $security.SetAccessRuleProtection($true,$false)
        $security.SetOwner([Security.Principal.SecurityIdentifier]::new('S-1-5-32-544'))
        foreach ($sid in @('S-1-5-32-544','S-1-5-18','S-1-5-32-545')) {
            $account = [Security.Principal.SecurityIdentifier]::new($sid)
            $rights = if ($sid -eq 'S-1-5-32-545') { 'ReadAndExecute' } else { 'FullControl' }
            $security.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new(
                $account,$rights,'ContainerInherit,ObjectInherit','None','Allow'))
        }
        $security
    }
    function Require-ProtectedRoot($Path, $Expected) {
        Require-Directory $Path
        $actual = Get-Acl -LiteralPath $Path
        $parts = [Security.AccessControl.AccessControlSections]'Owner,Access'
        if ($actual.GetSecurityDescriptorSddlForm($parts) -ne $Expected.GetSecurityDescriptorSddlForm($parts)) {
            throw 'A raiz de instalação já existe com permissões diferentes das esperadas.'
        }
    }

    Require-Directory $Source
    Require-Directory (Join-Path $Source 'Executor')
    $manifestBytes = [IO.File]::ReadAllBytes((Join-Path $Source 'build-manifest.json'))
    $sha = [Security.Cryptography.SHA256]::Create()
    try { $actualHash = [BitConverter]::ToString($sha.ComputeHash($manifestBytes)).Replace('-','') }
    finally { $sha.Dispose() }
    if ($actualHash -ne $ManifestHash) { throw 'O manifesto foi alterado antes da elevação.' }
    $manifest = [Text.Encoding]::UTF8.GetString($manifestBytes).TrimStart([char]0xfeff) | ConvertFrom-Json
    if ($manifest.Version -notmatch '^\d{1,5}\.\d{1,5}\.\d{1,5}$' -or
        $manifest.SourceCommit -notmatch '^[a-f0-9]{40}$' -or $manifest.Runtime -ne 'win-x64') {
        throw 'O manifesto da publicação não possui versão, commit e arquitetura válidos.'
    }

    $root = Join-Path ([Environment]::GetFolderPath('ProgramFiles')) 'Master Deploy'
    $drive = [IO.DriveInfo]::new([IO.Path]::GetPathRoot($root))
    $required = ($manifest.Components | Measure-Object -Property Bytes -Sum).Sum + 128MB
    if ($drive.AvailableFreeSpace -lt $required) { throw 'Espaço insuficiente para instalar a publicação.' }
    $acl = New-ProtectedAcl
    if (!(Test-Path -LiteralPath $root)) { [IO.Directory]::CreateDirectory($root,$acl) | Out-Null }
    Require-ProtectedRoot $root $acl
    $target = Join-Path $root $manifest.Version
    if (Test-Path -LiteralPath $target) {
        if (!$Replace) { throw 'A versão já existe na instalação protegida. Use ReplaceExisting para atualizar uma revisão da mesma versão.' }
        Require-ProtectedRoot $target $acl
        if (Get-Process MasterDeploy.Desktop,MasterDeploy.Executor -ErrorAction SilentlyContinue) {
            throw 'Encerre o Master Deploy antes de atualizar a revisão.'
        }
    }
    $staging = Join-Path $root ".stage-$([Guid]::NewGuid().ToString('N'))"
    [IO.Directory]::CreateDirectory($staging,$acl) | Out-Null
    [IO.Directory]::CreateDirectory((Join-Path $staging 'Executor'),$acl) | Out-Null

    $seen = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($file in $manifest.Components) {
        $relative = [string]$file.Path
        if ($relative -notmatch '^(?:[A-Za-z0-9_-]+/){0,3}[A-Za-z0-9_][A-Za-z0-9_.,+-]*$' -or
            $relative -match '(^|/)(con|prn|aux|nul|com[1-9]|lpt[1-9])(\.|$)' -or $relative.EndsWith('.') -or $file.Sha256 -notmatch '^[A-Fa-f0-9]{64}$' -or !$seen.Add($relative)) {
            throw "Entrada de publicação inválida: $relative"
        }
        $sourceFile = Join-Path $Source $relative
        $output = Join-Path $staging $relative
        Require-Directory (Split-Path -Parent $sourceFile)
        $inputItem = Get-Item -LiteralPath $sourceFile -Force
        if ($inputItem.PSIsContainer -or ($inputItem.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw "Componente redirecionado ou inválido: $relative"
        }
        $destinationDirectory = Split-Path -Parent $output
        # Create each parent with the package ACL before copying into it.
        $parent = $staging
        $segments = $relative.Split('/')
        for ($index=0; $index -lt $segments.Length-1; $index++) {
            $parent = Join-Path $parent $segments[$index]
            if (!(Test-Path -LiteralPath $parent)) { [IO.Directory]::CreateDirectory($parent,$acl) | Out-Null }
        }
        $reader = [IO.File]::Open($sourceFile,'Open','Read','Read')
        try {
            $writer = [IO.File]::Open($output,'CreateNew','Write','None')
            try { $reader.CopyTo($writer); $writer.Flush($true) }
            finally { $writer.Dispose() }
        }
        finally { $reader.Dispose() }
        if ((Get-Item -LiteralPath $output).Length -ne $file.Bytes -or
            (Get-FileHash -LiteralPath $output -Algorithm SHA256).Hash -ne $file.Sha256) {
            throw "Componente mudou durante a instalação: $relative"
        }
        # File ownership must stay administrative even if the installer is run with a split token.
        $fileAcl = Get-Acl -LiteralPath $output
        $fileAcl.SetOwner([Security.Principal.SecurityIdentifier]::new('S-1-5-32-544'))
        Set-Acl -LiteralPath $output -AclObject $fileAcl
    }
    foreach ($exe in @('MasterDeploy.Desktop.exe','Executor/MasterDeploy.Executor.exe')) {
        if (!$seen.Contains($exe) -or
            (Get-Item -LiteralPath (Join-Path $staging $exe)).VersionInfo.ProductVersion -ne "$($manifest.Version)+$($manifest.SourceCommit)") {
            throw "Versão ou executável ausente na publicação: $exe"
        }
    }
    $installedManifest = Join-Path $staging 'build-manifest.json'
    [IO.File]::WriteAllBytes($installedManifest,$manifestBytes)
    $manifestAcl = Get-Acl -LiteralPath $installedManifest
    $manifestAcl.SetOwner([Security.Principal.SecurityIdentifier]::new('S-1-5-32-544'))
    Set-Acl -LiteralPath $installedManifest -AclObject $manifestAcl
    if (Test-Path -LiteralPath $target) {
        if (!$Replace) { throw 'A versão foi instalada durante a cópia.' }
        Require-ProtectedRoot $target $acl
        if (Get-Process MasterDeploy.Desktop,MasterDeploy.Executor -ErrorAction SilentlyContinue) { throw 'Encerre o Master Deploy antes de trocar a revisão.' }
        $backup = Join-Path $root ".rollback-$($manifest.Version)-$([Guid]::NewGuid().ToString('N'))"
        [IO.Directory]::Move($target,$backup)
        try { [IO.Directory]::Move($staging,$target) }
        catch { [IO.Directory]::Move($backup,$target); throw }
    } else {
        [IO.Directory]::Move($staging,$target)
    }
}

$quote = { param([string]$value) "'" + $value.Replace("'","''") + "'" }
$source = & $quote $sourcePath
$expected = & $quote $manifestHash
$replace = if ($ReplaceExisting) { '$true' } else { '$false' }
$payload = "try { & { $($installer.ToString()) } $source $expected $replace; exit 0 } catch { exit 1 }"
$encoded = [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($payload))
$systemPowerShell = Join-Path ([Environment]::SystemDirectory) 'WindowsPowerShell/v1.0/powershell.exe'
$arguments = @('-NoLogo','-NoProfile','-NonInteractive','-EncodedCommand',$encoded)
$process = Start-Process -FilePath $systemPowerShell -Verb RunAs -WindowStyle Hidden -PassThru -Wait -ArgumentList $arguments -WorkingDirectory ([Environment]::SystemDirectory)
if ($process.ExitCode -ne 0) { throw "A instalação protegida terminou com código $($process.ExitCode)." }
$manifest = Get-Content -LiteralPath $manifestPath -Raw -Encoding UTF8 | ConvertFrom-Json
Join-Path ([Environment]::GetFolderPath('ProgramFiles')) "Master Deploy/$($manifest.Version)"
