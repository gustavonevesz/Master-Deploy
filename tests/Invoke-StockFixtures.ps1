$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '../scripts/Invoke-MasterHealthStock.ps1')

$original = @(
    '# original'
    '127.0.0.1 localhost'
    '1.2.3.4 foo MASTERHEALTH.CLOUDNEXCORE.COM.BR bar # keep'
    '2.3.4.5 masterhealth.cloudnexcore.com.br # old'
) -join "`r`n"
$expected = @(
    '# original'
    '127.0.0.1 localhost'
    '10.0.0.97 masterhealth.cloudnexcore.com.br'
    "1.2.3.4`tfoo bar # keep"
    '# old'
) -join "`r`n"
if ((Update-NexcoreHosts $original) -cne $expected -or (Update-NexcoreHosts $expected) -cne $expected) {
    throw 'The hosts update did not preserve aliases, comments or idempotence.'
}

$fixturePath = Join-Path $PSScriptRoot "../artifacts/stock-fixtures/$([Guid]::NewGuid().ToString('N'))"
$fixture = New-Item -ItemType Directory -Path $fixturePath -Force
$branding = Join-Path $PSScriptRoot '../assets/stock'
$pictureKey = "HKCU:\Software\MasterDeploy.Tests\$([Guid]::NewGuid().ToString('N'))"
$masterFixture = [pscustomobject]@{ Name = 'Master'; SID = [pscustomobject]@{ Value = 'S-1-5-21-1-2-3-1001' } }
$adminFixture = [pscustomobject]@{ Name = 'Admin'; SID = [pscustomobject]@{ Value = 'S-1-5-21-1-2-3-1002' } }
try {
    Set-StockAccountPicture $masterFixture $fixture.FullName (Join-Path $branding 'account-master.png') $pictureKey
    Set-StockAccountPicture $adminFixture $fixture.FullName (Join-Path $branding 'account-admin.png') $pictureKey
    Set-StockAccountPicture $masterFixture $fixture.FullName (Join-Path $branding 'account-master.png') $pictureKey
    $green = (Get-ItemProperty (Join-Path $pictureKey $masterFixture.SID.Value)).Image448
    $black = (Get-ItemProperty (Join-Path $pictureKey $adminFixture.SID.Value)).Image448
    if ($green -eq $black -or (Get-FileHash $green).Hash -eq (Get-FileHash $black).Hash) { throw 'Account pictures are not distinct.' }
    $img = [Drawing.Image]::FromFile($green)
    try { if ($img.Width -ne 448 -or $img.Height -ne 448) { throw 'Unexpected account tile size.' } } finally { $img.Dispose() }
    $approved = New-StockWallpaper $fixture.FullName (Join-Path $branding 'wallpaper.png') $null
    $null = New-StockWallpaper $fixture.FullName (Join-Path $branding 'wallpaper.png') $null
    if (!(Test-Path -LiteralPath $approved)) { throw 'Approved wallpaper missing.' }
} finally { if (Test-Path -LiteralPath $pictureKey) { Remove-Item -LiteralPath $pictureKey -Recurse -Force } }
Add-Type -AssemblyName System.Drawing
$logoFixture = Join-Path $fixture.FullName 'logo.png'
$logoBitmap = [Drawing.Bitmap]::new(100,50)
$logoGraphics = [Drawing.Graphics]::FromImage($logoBitmap)
try {
    $logoGraphics.Clear([Drawing.Color]::White)
    $logoBitmap.Save($logoFixture, [Drawing.Imaging.ImageFormat]::Png)
} finally { $logoGraphics.Dispose(); $logoBitmap.Dispose() }
$wallpaperFixture = New-StockWallpaper $fixture.FullName $null $logoFixture
$null = New-StockWallpaper $fixture.FullName $null $logoFixture
$image = [Drawing.Bitmap]::new($wallpaperFixture)
try {
    if ($image.Width -ne 3840 -or $image.Height -ne 2160 -or $image.GetPixel(0,0).ToArgb() -ne [Drawing.Color]::FromArgb(12,55,59).ToArgb() -or $image.GetPixel(1920,1080).ToArgb() -ne [Drawing.Color]::White.ToArgb()) { throw 'Wallpaper rendering differs.' }
} finally { $image.Dispose() }
$package = Join-Path $fixture.FullName 'chrome.msi'
$manifest = Join-Path $fixture.FullName 'catalog.json'
[IO.File]::WriteAllText($package, 'MSI fixture, never executed')
$record = @{ id = 'Chrome'; file = 'chrome.msi'; sha256 = (Get-FileHash -LiteralPath $package).Hash }
ConvertTo-Json -InputObject @($record) | Set-Content -LiteralPath $manifest -Encoding UTF8
$plan = @(Get-StockInstallPlan $manifest @('Chrome', 'Office'))
if ($plan.Count -ne 1 -or $plan[0].Arguments -ne "/i `"$package`" /qn /norestart") {
    throw 'The approved Chrome package should be planned without Office.'
}
$backupFile = Join-Path $fixture.FullName 'replace.txt'
[IO.File]::WriteAllText($backupFile, 'old')
[IO.File]::Replace($package, $backupFile, [NullString]::Value)
[IO.File]::WriteAllText($package, 'tampered')
$rejected = $false
try { $null = Get-StockInstallPlan $manifest @('Chrome') }
catch { $rejected = $_.Exception.Message -like 'Hash divergente*' }
if (!$rejected) { throw 'The package with a different digest was accepted.' }
$record.file = '../chrome.msi'
$record | ConvertTo-Json | Set-Content -LiteralPath $manifest -Encoding UTF8
$rejected = $false
try { $null = Get-StockInstallPlan $manifest @('Chrome') }
catch { $rejected = $_.Exception.Message -like 'Arquivo ou SHA-256 invalido*' }
if (!$rejected) { throw 'The out-of-catalog path was accepted.' }

# A legacy mixed catalog must retain Chrome and ignore Office without opening its files.
$record.file = 'chrome.msi'
[IO.File]::WriteAllText($package, 'MSI fixture, never executed')
$record.sha256 = (Get-FileHash -LiteralPath $package).Hash
ConvertTo-Json -InputObject @($record, @{ id = 'Office'; file = 'missing-office.exe' }) | Set-Content -LiteralPath $manifest -Encoding UTF8
$plan = @(Get-StockInstallPlan $manifest @('Chrome', 'Office'))
if ($plan.Count -ne 1 -or $plan[0].Id -ne 'Chrome') { throw 'Office was not excluded from the old mixed catalog.' }
$rejected = $false
try { Install-StockProduct ([pscustomobject]@{ Id = 'Office'; Path = 'missing-office.exe' }) }
catch { $rejected = $_.Exception.Message -like '*Master Setup*' }
if (!$rejected) { throw 'Office installer was accepted.' }
$micro = Join-Path $fixture.FullName 'microsip.exe'
[IO.File]::WriteAllText($micro, 'MicroSIP fixture, never executed')
@{ id = 'MicroSIP'; file = 'microsip.exe'; sha256 = (Get-FileHash -LiteralPath $micro).Hash; arguments = '/S' } |
    ConvertTo-Json | Set-Content -LiteralPath $manifest -Encoding UTF8
$preview = & (Join-Path $PSScriptRoot '../scripts/Invoke-MasterHealthStock.ps1') -InstallerManifest $manifest
if ('MicroSIP' -notin $preview.UserPackages) { throw 'The MicroSIP package should be planned for the user session.' }

'[]' | Set-Content -LiteralPath $manifest -Encoding UTF8
if (@(Get-StockInstallPlan $manifest @('Chrome')).Count -ne 0) { throw 'The empty catalog produced an install plan.' }

$rejected = $false
try {
    & (Join-Path $PSScriptRoot '../scripts/Invoke-MasterHealthStock.ps1') -Apply -TargetComputer 'MD-OTHER-TARGET' -Confirm:$false
} catch { $rejected = $_.Exception.Message -like 'Informe o nome exato*' }
if (!$rejected) { throw 'The mismatched computer name was accepted.' }
$repair = & (Join-Path $PSScriptRoot '../scripts/Invoke-MasterHealthStock.ps1') -RepairConfiguration
if (!$repair.RepairConfiguration -or $repair.ApprovedPackages.Count -ne 0) { throw 'Repair preview incorrectly planned installers.' }
$rejected = $false
try { & (Join-Path $PSScriptRoot '../scripts/Invoke-MasterHealthStock.ps1') -RepairConfiguration -InstallerManifest $manifest }
catch { $rejected = $_.Exception.Message -like 'A reparacao*' }
if (!$rejected) { throw 'Repair must reject installer manifests.' }

'Hosts, partial catalog, atomic replacement, digest, path, Office exclusion and destination fixtures passed.'

& {
    function Get-ItemProperty { [pscustomobject]@{ SetupSid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value } }
    function Start-Process { throw 'Windows Run requested elevation while the first-logon provisioner was active.' }
    $created = $false
    $mutex = [Threading.Mutex]::new($true, 'Local\MasterDeploy.Stock', [ref]$created)
    try {
        if (!$created) { throw 'The stock logon mutex already exists in the test session.' }
        & (Join-Path $PSScriptRoot '../scripts/Start-Stock.ps1')
    } finally {
        if ($created) { $mutex.ReleaseMutex() }
        $mutex.Dispose()
    }
}
'Duplicate elevation from Windows Run was suppressed while provisioning held the mutex.'
