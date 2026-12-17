[CmdletBinding(SupportsShouldProcess)]
param(
    [string]$InstallerManifest,
    [string]$TargetComputer,
    [string]$Wallpaper,
    [switch]$InstallMicroSip,
    [switch]$Apply
)

$ErrorActionPreference = 'Stop'

function Update-NexcoreHosts([string]$Content) {
    $name = 'masterhealth.cloudnexcore.com.br'
    $mapping = "10.0.0.97 $name"
    $endOfLine = if ($Content.Contains("`r`n")) { "`r`n" } elseif ($Content.Contains("`n")) { "`n" } else { [Environment]::NewLine }
    $lines = [Collections.Generic.List[string]]::new()
    $found = $false
    foreach ($line in ($Content -split '\r\n|\n|\r')) {
        $parts = $line -split '#', 2
        $fields = @($parts[0].Trim() -split '\s+')
        if ($fields.Count -lt 2 -or $name -notin $fields[1..($fields.Count - 1)]) {
            $lines.Add($line)
            continue
        }
        if (!$found) { $lines.Add($mapping); $found = $true }
        $aliases = @($fields[1..($fields.Count - 1)] | Where-Object { $_ -ne $name })
        $comment = if ($parts.Count -eq 2) { '#' + $parts[1] } else { '' }
        if ($aliases.Count) { $lines.Add(("$($fields[0])`t$($aliases -join ' ') $comment").TrimEnd()) }
        elseif ($comment) { $lines.Add($comment) }
    }
    if (!$found) {
        if ($lines.Count -and $lines[$lines.Count - 1] -eq '') { $lines.RemoveAt($lines.Count - 1) }
        $lines.Add($mapping)
        $lines.Add('')
    }
    return $lines -join $endOfLine
}

function Set-RegistryValue($Path, $Name, $Type, $Value) {
    if (!(Test-Path -LiteralPath $Path)) { [void](New-Item -Path $Path -Force) }
    [void](New-ItemProperty -Path $Path -Name $Name -PropertyType $Type -Value $Value -Force)
}

function Set-ChromeStockPolicy {
    $policy = 'HKLM:\SOFTWARE\Policies\Google\Chrome'
    $clinica = 'https://app.clinicanasnuvens.com.br/'
    $wetalkie = 'https://admin.wetalkie.net/login.jsf'
    $bookmarks = @(
        @{ name = 'Suporte Master'; url = 'https://apps.clickpontonet.com.br/suportemaster/admin/admin_main.php' }
        @{ name = 'Ouvidoria'; url = 'https://apps.clickpontonet.com.br/ouvidoriamaster/admin/' }
        @{ name = ([string]::Concat('Ocorr', [char]0xEA, 'ncias')); url = 'https://apps.clickpontonet.com.br/ocorrenciasmaster/admin/' }
        @{ name = ([string]::Concat('Cl', [char]0xED, 'nica nas Nuvens')); url = $clinica }
        @{ name = 'WeTalkie'; url = $wetalkie }
        @{ name = 'WhatsApp Web'; url = 'https://web.whatsapp.com/' }
        @{ name = 'Nexcore'; url = 'https://masterhealth.cloudnexcore.com.br/login' }
    )
    Set-RegistryValue $policy BookmarkBarEnabled DWord 1
    Set-RegistryValue $policy ManagedBookmarks String (ConvertTo-Json -InputObject $bookmarks -Compress)
    Set-RegistryValue $policy RestoreOnStartup DWord 4
    $startup = "$policy\RestoreOnStartupURLs"
    if (Test-Path -LiteralPath $startup) { Remove-Item -LiteralPath $startup }
    Set-RegistryValue $startup '1' String $clinica
    Set-RegistryValue $startup '2' String $wetalkie
}

function Invoke-SystemTool($Name, [string[]]$Arguments) {
    & (Join-Path "$env:SystemRoot\System32" $Name) @Arguments | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "$Name falhou (codigo $LASTEXITCODE)." }
}

function Set-ChromeDefaults($Folder) {
    if (!(Test-Path 'Registry::HKEY_LOCAL_MACHINE\SOFTWARE\Classes\ChromeHTML\shell\open\command')) {
        Write-Warning 'ChromeHTML indisponivel. Execute novamente depois de instalar o Chrome para todos os usuarios.'
        return
    }
    $path = Join-Path $Folder 'DefaultAppAssociations.xml'
    Invoke-SystemTool dism.exe @('/Online', "/Export-DefaultAppAssociations:$path")
    $associations = [xml](Get-Content -LiteralPath $path -Raw)
    $root = $associations.DocumentElement
    foreach ($id in 'http', 'https', '.htm', '.html') {
        $node = $root.SelectSingleNode("Association[@Identifier='$id']")
        if (!$node) {
            $node = $associations.CreateElement('Association')
            $node.SetAttribute('Identifier', $id)
            [void]$root.AppendChild($node)
        }
        $node.SetAttribute('ProgId', 'ChromeHTML')
        $node.SetAttribute('ApplicationName', 'Google Chrome')
    }
    $associations.Save($path)
    Invoke-SystemTool dism.exe @('/Online', "/Import-DefaultAppAssociations:$path")
}

function Get-StockAccount($Name, $GroupSid) {
    $account = Get-LocalUser -Name $Name -ErrorAction SilentlyContinue
    if (!$account) {
        $password = Read-Host "Defina a senha local de $Name" -AsSecureString
        try { $account = New-LocalUser -Name $Name -Password $password }
        finally { $password.Dispose() }
    }
    $group = Get-LocalGroup -SID $GroupSid
    if ($account.SID.Value -notin (Get-LocalGroupMember -Group $group).SID.Value) {
        Add-LocalGroupMember -Group $group -Member $account
    }
    return $account
}

function Set-MasterWallpaper($Account, $Folder, $Source) {
    $path = Join-Path $Folder 'MasterHealth.bmp'
    if ($Source) {
        Add-Type -AssemblyName System.Drawing
        $image = [Drawing.Image]::FromFile($Source)
        try {
            $bitmap = [Drawing.Bitmap]::new($image)
            try { $bitmap.Save($path, [Drawing.Imaging.ImageFormat]::Bmp) }
            finally { $bitmap.Dispose() }
        } finally { $image.Dispose() }
    } elseif (!(Test-Path -LiteralPath $path)) {
        Add-Type -AssemblyName System.Drawing
        $bitmap = [Drawing.Bitmap]::new(32, 32)
        $graphics = [Drawing.Graphics]::FromImage($bitmap)
        try {
            $graphics.Clear([Drawing.Color]::FromArgb(12, 55, 59))
            $bitmap.Save($path, [Drawing.Imaging.ImageFormat]::Bmp)
        } finally { $graphics.Dispose(); $bitmap.Dispose() }
    }
    $sid = $Account.SID.Value
    $profile = Get-CimInstance Win32_UserProfile -Filter "SID='$sid'"
    if (!$profile) {
        if (!('MasterDeploy.Stock.UserProfiles' -as [type])) {
            Add-Type -TypeDefinition @'
using System.Runtime.InteropServices;
using System.Text;
namespace MasterDeploy.Stock {
    public static class UserProfiles {
        [DllImport("userenv.dll", CharSet = CharSet.Unicode)]
        public static extern int CreateProfile(string sid, string name, StringBuilder path, uint length);
    }
}
'@
        }
        $profilePath = [Text.StringBuilder]::new(260)
        $result = [MasterDeploy.Stock.UserProfiles]::CreateProfile($sid, $Account.Name, $profilePath, $profilePath.Capacity)
        if ($result -ne 0) { throw "Falha ao criar perfil Master (HRESULT $result)." }
        $hiveFile = Join-Path $profilePath.ToString() 'NTUSER.DAT'
    } else {
        if ($profile.Loaded) { throw 'Encerre a sessao do usuario Master antes de aplicar o papel de parede.' }
        $hiveFile = Join-Path $profile.LocalPath 'NTUSER.DAT'
    }
    $mount = 'MasterDeployStock_' + [Guid]::NewGuid().ToString('N')
    Invoke-SystemTool reg.exe @('load', "HKU\$mount", $hiveFile)
    try {
        $hive = "Registry::HKEY_USERS\$mount"
        $desktop = "$hive\Software\Microsoft\Windows\CurrentVersion\Policies\System"
        Set-RegistryValue $desktop Wallpaper String $path
        Set-RegistryValue $desktop WallpaperStyle String '2'
        Set-RegistryValue "$hive\Software\Microsoft\Windows\CurrentVersion\Policies\ActiveDesktop" NoChangingWallPaper DWord 1
    } finally {
        [GC]::Collect()
        [GC]::WaitForPendingFinalizers()
        Invoke-SystemTool reg.exe @('unload', "HKU\$mount")
    }
}

function Get-StockInstallPlan([string]$Manifest, [string[]]$Products) {
    if (!$Manifest) { return }
    $manifestFile = Get-Item -LiteralPath $Manifest
    $root = $manifestFile.DirectoryName
    $entries = Get-Content -LiteralPath $manifestFile.FullName -Raw -Encoding UTF8 | ConvertFrom-Json
    $seen = @{}
    foreach ($entry in $entries) {
        if ($entry.id -notin $Products -or $seen.ContainsKey($entry.id)) { throw "Produto desconhecido ou repetido: $($entry.id)" }
        $seen[$entry.id] = $true
        if ($entry.file -notmatch '^[\w .()+-]+\.(msi|exe)$' -or $entry.sha256 -notmatch '^[0-9a-fA-F]{64}$') {
            throw "Arquivo ou SHA-256 invalido para $($entry.id)."
        }
        $path = Join-Path $root $entry.file
        if ((Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -ne $entry.sha256) { throw "Hash divergente para $($entry.id)." }
        $ext = [IO.Path]::GetExtension($entry.file)
        $xml = $null
        if ($entry.id -eq 'Office') {
            if ($ext -ne '.exe' -or $entry.configuration -notmatch '^[\w .()+-]+\.xml$' -or $entry.configurationSha256 -notmatch '^[0-9a-fA-F]{64}$') {
                throw 'O Office Deployment Tool exige EXE e XML corporativo com hashes.'
            }
            $xml = Join-Path $root $entry.configuration
            if ((Get-FileHash -LiteralPath $xml -Algorithm SHA256).Hash -ne $entry.configurationSha256) { throw 'Hash divergente para o XML do Office.' }
            $arguments = "/configure `"$xml`""
        } elseif ($ext -eq '.msi') {
            $arguments = "/i `"$path`" /qn /norestart"
        } else {
            $arguments = [string]$entry.arguments
            if ([string]::IsNullOrWhiteSpace($arguments) -or $arguments -match '[\r\n]') {
                throw "Informe os parametros silenciosos oficiais da versao de $($entry.id)."
            }
        }
        [pscustomobject]@{ Id = $entry.id; Path = $path; Arguments = $arguments; Hash = $entry.sha256; Xml = $xml; XmlHash = $entry.configurationSha256 }
    }
}

function Install-StockProduct($Product) {
    $files = @()
    try {
        foreach ($file in @(@{ Path = $Product.Path; Hash = $Product.Hash }, @{ Path = $Product.Xml; Hash = $Product.XmlHash })) {
            if (!$file.Path) { continue }
            $handle = [IO.File]::Open($file.Path, 'Open', 'Read', 'Read')
            $files += $handle
            if ((Get-FileHash -InputStream $handle -Algorithm SHA256).Hash -ne $file.Hash) { throw 'O pacote mudou desde a pre-verificacao.' }
        }
        $executable = if ([IO.Path]::GetExtension($Product.Path) -eq '.msi') { "$env:SystemRoot\System32\msiexec.exe" } else { $Product.Path }
        $process = Start-Process -FilePath $executable -ArgumentList $Product.Arguments -WorkingDirectory (Split-Path -Parent $Product.Path) -PassThru -Wait
        if ($process.ExitCode -notin 0, 3010, 1641) { throw "Instalador retornou $($process.ExitCode)." }
        return $process.ExitCode
    } finally { foreach ($file in $files) { $file.Dispose() } }
}

if ($MyInvocation.InvocationName -eq '.') { return }

$products = 'Chrome', 'Nextcloud', 'Thunderbird', 'Office', 'WinRAR', 'MicroSIP', 'AnyDesk', 'TeamViewer', 'Flameshot', 'Audacity', 'LibreOffice', 'Firefox'
$installers = @(Get-StockInstallPlan $InstallerManifest $products)
if ($Wallpaper) {
    $Wallpaper = (Get-Item -LiteralPath $Wallpaper).FullName
    if ([IO.Path]::GetExtension($Wallpaper) -notin '.jpg', '.jpeg', '.bmp') { throw 'Use papel de parede JPG ou BMP.' }
}
$microSip = $installers | Where-Object Id -eq 'MicroSIP'
$summary = [ordered]@{
    Target = $env:COMPUTERNAME
    ApprovedPackages = @($installers.Id | Where-Object { $_ })
    MissingPackages = @($products | Where-Object { $_ -notin $installers.Id })
    UserPackages = @($microSip.Id | Where-Object { $_ })
    Wallpaper = $Wallpaper
}
if (!$Apply) { [pscustomobject]$summary; return }
if (!$TargetComputer -or $TargetComputer -ne $env:COMPUTERNAME) { throw 'Informe o nome exato do computador de destino com -TargetComputer.' }
$action = if ($InstallMicroSip) { 'Instala o MicroSIP na conta Master' } else { 'Aplica Master Health Estoque ao Windows em execucao' }
if (!$PSCmdlet.ShouldProcess($TargetComputer, $action)) { return }
$ConfirmPreference = 'None'
$current = [Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent())
$os = Get-CimInstance Win32_OperatingSystem
if ($os.ProductType -ne 1 -or $os.Caption -notlike '*Windows 10*' -or ![Environment]::Is64BitProcess) {
    throw 'Execute no Windows 10 x64 do destino, com PowerShell de 64 bits.'
}
$isAdmin = $current.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if ($InstallMicroSip) {
    if ($isAdmin -or $current.Identity.Name -ne "$env:COMPUTERNAME\Master") {
        throw 'Instale o MicroSIP no PowerShell da conta local Master, sem elevar para Admin.'
    }
    if (!$microSip) { throw 'O catalogo precisa conter o pacote MicroSIP aprovado.' }
    $code = Install-StockProduct $microSip
    [pscustomobject]@{ Product = 'MicroSIP'; ExitCode = $code; Reboot = $code -ne 0 }
    return
}
if (!$isAdmin) { throw 'Execute o provisionamento da maquina em PowerShell elevado.' }
$adminSid = 'S-1-5-32-544'
$disabled = Get-LocalUser | Where-Object { $_.Name -in 'Admin', 'Master' -and !$_.Enabled }
if ($disabled) { throw 'Revise as contas Admin ou Master desabilitadas antes de provisionar.' }
$master = Get-LocalUser -Name Master -ErrorAction SilentlyContinue
if ($master -and $master.SID.Value -in (Get-LocalGroupMember -SID $adminSid).SID.Value) {
    throw 'A conta Master existente pertence a Administradores. Revise essa conta antes de provisionar.'
}
$folder = Join-Path $env:ProgramFiles 'Master Health Estoque'
[void](New-Item -Path $folder -ItemType Directory -Force)
$reportPath = Join-Path $folder 'install-results.json'
$results = [ordered]@{}
if (Test-Path -LiteralPath $reportPath) {
    foreach ($record in (Get-Content -LiteralPath $reportPath -Raw | ConvertFrom-Json)) {
        if ($record.Product -in $products) { $results[$record.Product] = $record }
    }
}
foreach ($product in $products) {
    if ($product -eq 'MicroSIP') { continue }
    $installer = $installers | Where-Object Id -eq $product
    if (!$installer) { continue }
    $previous = $results[$product]
    if ($null -ne $previous.ExitCode -and $previous.ExitCode -in 0, 3010, 1641 -and
        $previous.Hash -eq $installer.Hash -and $previous.XmlHash -eq $installer.XmlHash) {
        if (!$previous.Reboot -or (Get-Date -Date $previous.FinishedAt) -lt $os.LastBootUpTime) {
            $previous.Reboot = $false
            continue
        }
        throw "Reinicie o Windows antes de retomar a instalacao de $product."
    }
    $exitCode = $null
    Write-Host "Instalando $product..."
    $elapsed = [Diagnostics.Stopwatch]::StartNew()
    try {
        $exitCode = Install-StockProduct $installer
        $results[$product] = [pscustomobject]@{ Product = $product; ExitCode = $exitCode; Reboot = $exitCode -ne 0
            FinishedAt = (Get-Date).ToString('o'); Hash = $installer.Hash; XmlHash = $installer.XmlHash; Seconds = [Math]::Round($elapsed.Elapsed.TotalSeconds, 1) }
    } catch {
        $results[$product] = [pscustomobject]@{ Product = $product; Error = $_.Exception.Message; Seconds = [Math]::Round($elapsed.Elapsed.TotalSeconds, 1) }
        Write-Warning "$product falhou. Consulte o relatorio."
    }
    ConvertTo-Json -InputObject @($results.Values) | Set-Content -LiteralPath "$reportPath.tmp" -Encoding UTF8
    Move-Item -LiteralPath "$reportPath.tmp" -Destination $reportPath -Force
    if ($exitCode -in 3010, 1641) { throw 'O instalador solicitou uma reinicializacao. Retome apos reiniciar.' }
}

$hostsPath = "$env:SystemRoot\System32\drivers\etc\hosts"
$reader = [IO.StreamReader]::new($hostsPath, [Text.Encoding]::GetEncoding(28591), $true)
try {
    $oldHosts = $reader.ReadToEnd()
    $hostsEncoding = $reader.CurrentEncoding
} finally { $reader.Dispose() }
$newHosts = Update-NexcoreHosts $oldHosts
if ($newHosts -cne $oldHosts) {
    $tempHosts = Join-Path (Split-Path -Parent $hostsPath) ([IO.Path]::GetRandomFileName())
    try {
        [IO.File]::WriteAllText($tempHosts, $newHosts, $hostsEncoding)
        [IO.File]::Replace($tempHosts, $hostsPath, [NullString]::Value)
    } finally {
        if ([IO.File]::Exists($tempHosts)) { [IO.File]::Delete($tempHosts) }
    }
}
Set-ChromeStockPolicy
Set-ChromeDefaults $folder
[void](Get-StockAccount 'Admin' $adminSid)
$master = Get-StockAccount 'Master' 'S-1-5-32-545'
Set-MasterWallpaper $master $folder $Wallpaper
$summary.Results = @($results.Values | Where-Object { $_.Product -in $installers.Id })
[pscustomobject]$summary
