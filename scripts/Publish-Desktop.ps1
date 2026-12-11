param([string]$Dotnet = 'dotnet')
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Push-Location $root
try {
    $status = & git status --porcelain --untracked-files=normal
    if ($LASTEXITCODE -ne 0 -or $status) { throw 'Publique a partir de uma árvore Git limpa.' }
    $commit = (& git rev-parse HEAD).Trim()
    if ($LASTEXITCODE -ne 0) { throw 'Não foi possível identificar o commit.' }
    $desktop = 'src/MasterDeploy.Desktop/MasterDeploy.Desktop.csproj'
    $auxiliary = 'src/MasterDeploy.Executor/MasterDeploy.Executor.csproj'
    $version = ([xml](Get-Content -LiteralPath $desktop -Raw)).Project.PropertyGroup.Version
    if ($version -ne ([xml](Get-Content -LiteralPath $auxiliary -Raw)).Project.PropertyGroup.Version) {
        throw 'O desktop e o auxiliar precisam ter a mesma versão.'
    }
    $build = "$version-$($commit.Substring(0,12))"
    $output = Join-Path $root "artifacts/releases/$build"
    if (Test-Path -LiteralPath $output) { throw "O diretório desta publicação já existe: $output" }

    function Publish-Project($Project, $Destination) {
        $arguments = @('publish', $Project, '-c', 'Release', '-r', 'win-x64', '--self-contained', 'true',
            '-p:NuGetLockFilePath=obj/packages.publish.lock.json', "-p:SourceRevisionId=$commit",
            '-p:DebugType=None', '-p:DebugSymbols=false', '-o', $Destination)
        & $Dotnet @arguments
        if ($LASTEXITCODE -ne 0) { throw "Falha ao publicar $Project" }
    }
    Publish-Project $desktop $output
    Publish-Project $auxiliary (Join-Path $output 'Executor')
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
