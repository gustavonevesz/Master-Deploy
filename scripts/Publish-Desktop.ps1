param([string]$Dotnet = 'dotnet', [Parameter(Mandatory)][string]$QemuDistribution,
    [string]$StockCatalog, [string]$StockWallpaper, [string]$StockLogo, [string]$StockExtensions)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$stockAssets = Join-Path $root 'assets/stock'
if ($StockCatalog -and !$StockWallpaper -and !$StockLogo) { $StockWallpaper = Join-Path $stockAssets 'wallpaper.png' }
$qemuSource = (Resolve-Path -LiteralPath $QemuDistribution).ProviderPath
if ($StockCatalog) { $StockCatalog = (Resolve-Path -LiteralPath $StockCatalog).ProviderPath }
if ($StockWallpaper) { $StockWallpaper = (Resolve-Path -LiteralPath $StockWallpaper).ProviderPath }
if ($StockLogo) { $StockLogo = (Resolve-Path -LiteralPath $StockLogo).ProviderPath }
if ($StockExtensions) { $StockExtensions = (Resolve-Path -LiteralPath $StockExtensions).ProviderPath }
if ($StockWallpaper -and $StockLogo) { throw 'Selecione papel de parede pronto ou logomarca PNG.' }
Push-Location $root
try {
    $status = & git status --porcelain --untracked-files=normal
    if ($LASTEXITCODE -ne 0 -or $status) { throw 'Publique a partir de uma árvore Git limpa.' }
    $commit = (& git rev-parse HEAD).Trim()
    if ($LASTEXITCODE -ne 0) { throw 'Não foi possível identificar o commit.' }
    $desktop = 'src/MasterDeploy.Desktop/MasterDeploy.Desktop.csproj'
    $auxiliary = 'src/MasterDeploy.Executor/MasterDeploy.Executor.csproj'
    $version = ([xml](Get-Content -LiteralPath $desktop -Raw)).SelectSingleNode('/Project/PropertyGroup/Version').InnerText
    $helperVersion = ([xml](Get-Content -LiteralPath $auxiliary -Raw)).SelectSingleNode('/Project/PropertyGroup/Version').InnerText
    if (!$version -or $version -ne $helperVersion) {
        throw 'O desktop e o auxiliar precisam ter a mesma versão.'
    }
    $build = "$version-$($commit.Substring(0,12))"
    if ($StockCatalog) {
        $catalogHash = (Get-FileHash -LiteralPath $StockCatalog -Algorithm SHA256).Hash
        $build += "-estoque-$($catalogHash.Substring(0,12).ToLowerInvariant())"
        if ($StockWallpaper) {
            $wallpaperHash = (Get-FileHash -LiteralPath $StockWallpaper -Algorithm SHA256).Hash
            $build += "-$($wallpaperHash.Substring(0,12).ToLowerInvariant())"
        }
        foreach ($inputFile in @($StockLogo, $StockExtensions)) {
            if ($inputFile) { $build += "-$((Get-FileHash -LiteralPath $inputFile).Hash.Substring(0,12).ToLowerInvariant())" }
        }
    } elseif ($StockWallpaper -or $StockLogo -or $StockExtensions) {
        throw 'Informe o catálogo ao incluir papel de parede no pacote Estoque.'
    }
    $output = Join-Path $root "artifacts/releases/$build"
    if (Test-Path -LiteralPath $output) { throw "O diretório desta publicação já existe: $output" }

    $stockEntries = @()
    if ($StockCatalog) {
        . (Join-Path $PSScriptRoot 'Invoke-MasterHealthStock.ps1')
        if ($StockExtensions) { $null = @(Get-StockChromeExtensions $StockExtensions) }
        if ($StockLogo -and [IO.Path]::GetExtension($StockLogo) -ne '.png') { throw 'Use logomarca oficial PNG.' }
        $stockEntries = @(Get-StockInstallPlan $StockCatalog @('Chrome', 'Nextcloud', 'Thunderbird', 'Office',
            'WinRAR', 'MicroSIP', 'AnyDesk', 'TeamViewer', 'Flameshot', 'Audacity', 'LibreOffice', 'Firefox'))
        foreach ($entry in $stockEntries) {
            $publisher = switch ($entry.Id) {
                'AnyDesk' { 'AnyDesk Software' }
                'TeamViewer' { 'TeamViewer' }
                'WinRAR' { 'win\.rar|RARLAB' }
                'Office' { '(?:^|,\s*)O=Microsoft Corporation(?:,|$)' }
            }
            if (!$publisher) { continue }
            $sig = Get-AuthenticodeSignature -LiteralPath $entry.Path
            if ($sig.Status -ne 'Valid' -or $sig.SignerCertificate.Subject -notmatch $publisher) {
                throw "O instalador de $($entry.Id) precisa de uma assinatura válida do fornecedor."
            }
        }
    }

    function Publish-Project($Project, $Destination) {
        $arguments = @('publish', $Project, '-c', 'Release', '-r', 'win-x64', '--self-contained', 'true',
            '-p:NuGetLockFilePath=obj/packages.publish.lock.json', "-p:SourceRevisionId=$commit",
            '-p:DebugType=None', '-p:DebugSymbols=false', '-o', $Destination)
        & $Dotnet @arguments
        if ($LASTEXITCODE -ne 0) { throw "Falha ao publicar $Project" }
    }
    Publish-Project $desktop $output
    Publish-Project $auxiliary (Join-Path $output 'Executor')
    Publish-Project 'lab/MasterDeploy.StorageLab' (Join-Path $output 'Engine/Runner')
    $bundle = New-Item -ItemType Directory -Path (Join-Path $output 'Engine/Qemu')
    $firmware = New-Item -ItemType Directory -Path (Join-Path $bundle.FullName 'share')
    foreach ($name in @('qemu-system-x86_64.exe','qemu-img.exe','VERSION','COPYING','COPYING.LIB','README.rst')) {
        Copy-Item -LiteralPath (Join-Path $qemuSource $name) -Destination $bundle.FullName
    }
    Get-ChildItem -LiteralPath $qemuSource -File -Filter '*.dll' | Copy-Item -Destination $bundle.FullName
    Get-ChildItem -LiteralPath (Join-Path $qemuSource 'share') -File | Copy-Item -Destination $firmware.FullName
    if ($StockCatalog) {
        Add-Type -AssemblyName System.IO.Compression
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        $zipFile = Join-Path $output 'Engine/stock.zip'
        $zip = [IO.Compression.ZipFile]::Open($zipFile, [IO.Compression.ZipArchiveMode]::Create)
        try {
            $names = @{}
            $items = @(
                @{ Path = $StockCatalog; Name = 'catalog.json' }
                @{ Path = (Join-Path $PSScriptRoot 'Start-Stock.ps1'); Name = 'Start-Stock.ps1' }
                @{ Path = (Join-Path $PSScriptRoot 'Invoke-MasterHealthStock.ps1'); Name = 'Invoke-MasterHealthStock.ps1' }
            )
            foreach ($entry in $stockEntries) {
                $items += @{ Path = $entry.Path; Name = [IO.Path]::GetFileName($entry.Path) }
                if ($entry.Xml) { $items += @{ Path = $entry.Xml; Name = [IO.Path]::GetFileName($entry.Xml) } }
            }
            if ($StockWallpaper) {
                $ext = [IO.Path]::GetExtension($StockWallpaper)
                if ($ext -notin '.bmp', '.jpg', '.jpeg', '.png') { throw 'O papel de parede precisa estar em PNG, BMP ou JPG.' }
                $items += @{ Path = $StockWallpaper; Name = "wallpaper$ext" }
            }
            if ($StockLogo) { $items += @{ Path = $StockLogo; Name = 'logo.png' } }
            if ($StockExtensions) { $items += @{ Path = $StockExtensions; Name = 'chrome-extensions.json' } }
            foreach ($name in 'account-master.png', 'account-admin.png') { $items += @{ Path = (Join-Path $stockAssets $name); Name = $name } }
            foreach ($item in $items) {
                if ($names.ContainsKey($item.Name)) { throw "Arquivo repetido no pacote Estoque: $($item.Name)" }
                $names[$item.Name] = $true
                $packed = $zip.CreateEntry($item.Name, [IO.Compression.CompressionLevel]::NoCompression)
                $packed.LastWriteTime = [DateTimeOffset]::new(2000, 1, 1, 0, 0, 0, [TimeSpan]::Zero)
                $inputFile = [IO.File]::OpenRead($item.Path)
                try {
                    $entryStream = $packed.Open()
                    try { $inputFile.CopyTo($entryStream) }
                    finally { $entryStream.Dispose() }
                } finally { $inputFile.Dispose() }
            }
        } finally { $zip.Dispose() }
    }
    $executables = @('MasterDeploy.Desktop.exe', 'Executor/MasterDeploy.Executor.exe')
    foreach ($file in $executables) {
        $exe = Get-Item -LiteralPath (Join-Path $output $file)
        if ($exe.VersionInfo.ProductVersion -ne "$version+$commit") {
            throw "A versão de $file diverge do commit da publicação."
        }
    }
    $files = @(Get-ChildItem -LiteralPath $output -File -Recurse | ForEach-Object {
        [ordered]@{
            Path = $_.FullName.Substring($output.Length + 1).Replace('\','/')
            Bytes = $_.Length
            Sha256 = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash
        }
    })
    [ordered]@{ Version=$version; SourceCommit=$commit; Build=$build; Runtime='win-x64'; Components=$files } |
        ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $output 'build-manifest.json') -Encoding UTF8
    Write-Output $output
}
finally { Pop-Location }
