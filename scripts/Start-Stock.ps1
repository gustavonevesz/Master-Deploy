param([switch]$Interactive)

$ErrorActionPreference = 'Stop'
$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
$principal = [Security.Principal.WindowsPrincipal]::new($identity)
$isAdmin = $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
$isMaster = $identity.Name -eq "$env:COMPUTERNAME\Master"
$provisioner = Join-Path $PSScriptRoot 'Invoke-MasterHealthStock.ps1'
$catalog = Join-Path $PSScriptRoot 'catalog.json'
$done = Join-Path $PSScriptRoot 'machine-complete.json'
$setupKey = 'HKLM:\SOFTWARE\MasterDeploy\Stock'
$powershell = Join-Path ([Environment]::SystemDirectory) 'WindowsPowerShell\v1.0\powershell.exe'
$launch = "-NoProfile -ExecutionPolicy RemoteSigned -File `"$PSCommandPath`""
$machineLock = 'Local\MasterDeploy.Stock'

if ($isMaster) {
    $userState = 'HKCU:\Software\MasterDeploy\Stock'
    if (!(Test-Path -LiteralPath $done) -or
        (Get-ItemProperty -LiteralPath $userState -Name MicroSipReady -ErrorAction SilentlyContinue).MicroSipReady -eq 1) { return }
    try {
        $micro = & $provisioner -InstallerManifest $catalog -TargetComputer $env:COMPUTERNAME -Apply -InstallMicroSip -Confirm:$false
        if ($micro.Reboot) { throw 'Reinicie o Windows e entre novamente na conta Master.' }
        [void](New-Item -Path $userState -Force)
        [void](New-ItemProperty -LiteralPath $userState -Name MicroSipReady -PropertyType DWord -Value 1 -Force)
    } catch {
        $_.Exception.Message | Set-Content -LiteralPath (Join-Path $env:LOCALAPPDATA 'MasterDeploy-MicroSIP.txt') -Encoding UTF8
    }
    return
}

if (Test-Path -LiteralPath $done) { return }
if (!$Interactive) {
    $setupSid = (Get-ItemProperty -LiteralPath $setupKey -Name SetupSid -ErrorAction SilentlyContinue).SetupSid
    if ($identity.User.Value -eq $setupSid) {
        # Windows Run can start during the same logon, while FirstLogonCommands already owns provisioning.
        try {
            $active = [Threading.Mutex]::OpenExisting($machineLock, [Security.AccessControl.MutexRights]::Synchronize)
            $active.Dispose()
            return
        }
        catch [Threading.WaitHandleCannotBeOpenedException] { }
        catch [UnauthorizedAccessException] { return }
        Start-Process -FilePath $powershell -ArgumentList "$launch -Interactive" -Verb RunAs
    }
    return
}

try {
    if (!$isAdmin) { throw 'Entre pela primeira vez no Windows usando a conta administrativa do OOBE.' }
    $mutex = [Threading.Mutex]::new($false, $machineLock)
    try {
        try { $acquired = $mutex.WaitOne(0) }
        catch [Threading.AbandonedMutexException] { $acquired = $true }
        if (!$acquired -or (Test-Path -LiteralPath $done)) { return }

        [void](New-Item -Path $setupKey -Force)
        [void](New-ItemProperty -LiteralPath $setupKey -Name SetupSid -Value $identity.User.Value -Force)
        $runKey = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Run'
        [void](New-ItemProperty -LiteralPath $runKey -Name MasterDeployStock -Value "`"$powershell`" -WindowStyle Hidden $launch" -Force)

        $options = @{ InstallerManifest = $catalog; TargetComputer = $env:COMPUTERNAME; Apply = $true; Confirm = $false }
        foreach ($name in 'wallpaper.png', 'wallpaper.jpg', 'wallpaper.jpeg', 'wallpaper.bmp') {
            $path = Join-Path $PSScriptRoot $name
            if (Test-Path -LiteralPath $path) { $options.Wallpaper = $path; break }
        }
        $logo = Join-Path $PSScriptRoot 'logo.png'
        if (Test-Path -LiteralPath $logo) { $options.Logo = $logo }
        $extensions = Join-Path $PSScriptRoot 'chrome-extensions.json'
        if (Test-Path -LiteralPath $extensions) { $options.ChromeExtensions = $extensions }
        $result = & $provisioner @options
        if (@($result.Results | Where-Object Error).Count) { throw 'Houve falha em um instalador. Consulte install-results.json e entre novamente para retomar.' }
        if (@($result.Results | Where-Object Reboot).Count) { throw 'Reinicie o Windows e entre novamente para concluir o perfil Estoque.' }

        ConvertTo-Json -InputObject $result -Depth 5 | Set-Content -LiteralPath "$done.tmp" -Encoding UTF8
        Move-Item -LiteralPath "$done.tmp" -Destination $done -Force
    } finally {
        if ($acquired) { $mutex.ReleaseMutex() }
        $mutex.Dispose()
    }
} catch {
    $_.Exception.Message | Set-Content -LiteralPath (Join-Path $PSScriptRoot 'machine-error.txt') -Encoding UTF8
    Add-Type -AssemblyName PresentationFramework
    [void][Windows.MessageBox]::Show($_.Exception.Message, 'Master Health Estoque')
}
