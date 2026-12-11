[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Runner,
    [Parameter(Mandatory)][string]$Qemu,
    [Parameter(Mandatory)][string]$Iso,
    [Parameter(Mandatory)][string]$GoldenDirectory,
    [Parameter(Mandatory)][string]$Workspace,
    [long[]]$Capacities = @(120000000000L, 240000000000L, 480000000000L, 500000000000L, 1000000000000L),
    [switch]$Whpx
)
$ErrorActionPreference = 'Stop'
$master = (Resolve-Path -LiteralPath $GoldenDirectory).ProviderPath
$source = Get-Content -LiteralPath (Join-Path $master 'relatorio.json') -Raw -Encoding UTF8 | ConvertFrom-Json
$target = (New-Item -ItemType Directory -Path $Workspace).FullName
$mode = if ($Whpx) { 'adapt-whpx' } else { 'adapt' }
$results = [Collections.Generic.List[object]]::new()
foreach ($capacity in $Capacities) {
    if ($capacity -eq $source.VirtualBytes) {
        $golden = Join-Path $master 'target.qcow2'
        $recorded = ($source.Disks | Where-Object File -eq 'target.qcow2').AfterSha256
        $passed = $source.Mode -eq 'legacy' -and $source.Success -and $source.LayoutVerified -and $recorded -and
            (Get-FileHash -LiteralPath $golden -Algorithm SHA256).Hash -eq $recorded
        $results.Add([ordered]@{ Bytes = $capacity; Passed = $passed; ReusedExact = $true; Report = (Join-Path $master 'relatorio.json') })
        $results.ToArray() | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $target 'matrix.json') -Encoding UTF8
        if (!$passed) { throw "O mestre de $capacity bytes não passou na revalidação." }
        continue
    }
    $run = (New-Item -ItemType Directory -Path (Join-Path $target ([string]$capacity))).FullName
    & $Runner $mode $Qemu $Iso $run $master $capacity $source.IsoSha256 $source.ImageIndex
    $code = $LASTEXITCODE
    $reportPath = Get-ChildItem -LiteralPath $run -Directory -Filter 'run-*' |
        ForEach-Object { Join-Path $_.FullName 'relatorio.json' } | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
    $report = if ($reportPath) { Get-Content -LiteralPath $reportPath -Raw -Encoding UTF8 | ConvertFrom-Json }
    $passed = $code -eq 0 -and $report.Success -and $report.LayoutVerified -and
        $report.VirtualBytes -eq $capacity -and $report.GoldenSource.Sha256 -and
        $report.GuestLog -notmatch 'DEPLOY:apply-start'
    $results.Add([ordered]@{ Bytes = $capacity; Passed = $passed; RunnerExit = $code; Report = $reportPath })
    $results.ToArray() | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $target 'matrix.json') -Encoding UTF8
    if (!$passed) { throw "A adaptação de $capacity bytes não passou. Relatório: $reportPath" }
}