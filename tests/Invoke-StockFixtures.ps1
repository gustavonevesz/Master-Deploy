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

$office = Join-Path $fixture.FullName 'office.exe'
$xml = Join-Path $fixture.FullName 'office-config.xml'
[IO.File]::WriteAllText($office, 'Office fixture, never executed')
[IO.File]::WriteAllText($xml, '<Configuration />')
@{
    id = 'Office'
    file = 'office.exe'
    sha256 = (Get-FileHash -LiteralPath $office).Hash
    configuration = 'office-config.xml'
    configurationSha256 = (Get-FileHash -LiteralPath $xml).Hash
} | ConvertTo-Json | Set-Content -LiteralPath $manifest -Encoding UTF8
$plan = @(Get-StockInstallPlan $manifest @('Office'))
if ($plan.Count -ne 1 -or $plan[0].Arguments -ne "/configure `"$xml`"") { throw 'The sealed Office configuration was not planned.' }
[IO.File]::WriteAllText($xml, '<Changed />')
$rejected = $false
try { $null = Get-StockInstallPlan $manifest @('Office') }
catch { $rejected = $_.Exception.Message -like 'Hash divergente para o XML*' }
if (!$rejected) { throw 'The changed Office configuration was accepted.' }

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

'Hosts, partial catalog, atomic replacement, digest, path, Office XML and destination fixtures passed.'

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
