$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
$ProgressPreference = 'SilentlyContinue'
$WarningPreference = 'SilentlyContinue'

$disks = @(Get-Disk)
$partitions = @(Get-Partition -ErrorAction SilentlyContinue -ErrorVariable partitionErrors)
$diskDrives = @(Get-CimInstance -ClassName Win32_DiskDrive -ErrorAction SilentlyContinue -ErrorVariable diskDriveErrors)
$pnp = @(Get-CimInstance -ClassName Win32_PnPEntity -Filter "Service='UASPStor' OR Service='USBSTOR' OR PNPClass='DiskDrive'" -ErrorAction SilentlyContinue -ErrorVariable pnpErrors)
$pageFiles = @(Get-CimInstance -ClassName Win32_PageFileUsage -ErrorAction SilentlyContinue -ErrorVariable pagingErrors)

function Get-UsbStorageTransport([string]$instance) {
    # Walk only the enumerated disk's PnP ancestry. Never infer transport from another adapter.
    $visited = @{}
    try {
        for ($depth = 0; $depth -lt 6 -and $instance -and !$visited.ContainsKey($instance); $depth++) {
            $visited[$instance] = $true
            $properties = @(Get-PnpDeviceProperty -InstanceId $instance -KeyName 'DEVPKEY_Device_Service','DEVPKEY_Device_Parent' -ErrorAction Stop)
            $service = ($properties | Where-Object KeyName -eq 'DEVPKEY_Device_Service').Data
            if ($service -eq 'UASPStor') { return 'UASP' }
            if ($service -eq 'USBSTOR') { return 'BOT' }
            $instance = ($properties | Where-Object KeyName -eq 'DEVPKEY_Device_Parent').Data
        }
    } catch { }
    return $null
}

function Find-DriveDisk([string] $path) {
    if ($path -notmatch '^[A-Z]:\\') { return $null }
    $letter = $path.Substring(0, 1)
    $partitionsForLetter = @($partitions | Where-Object { [string]$_.DriveLetter -eq $letter })
    if ($partitionsForLetter.Count -ne 1) { return $null }
    $number = [int]$partitionsForLetter[0].DiskNumber
    if (@($disks | Where-Object { $_.Number -eq $number }).Count -ne 1) { return $null }
    return $number
}

$windowsDisk = Find-DriveDisk ([Environment]::SystemDirectory)
$pagingDisks = @()
$criticalIssues = @()
if ($partitionErrors -or $null -eq $windowsDisk) {
    $criticalIssues += 'Mapeamento da unidade de Windows incompleto.'
}
if ($pagingErrors) { $criticalIssues += 'Consulta de arquivos de paginação indisponível.' }
foreach ($pageFile in $pageFiles) {
    $pagingDisk = Find-DriveDisk $pageFile.Name
    if ($null -eq $pagingDisk) { $criticalIssues += 'Mapeamento de arquivo de paginação incompleto.' }
    else { $pagingDisks += $pagingDisk }
}
$record = [ordered]@{
    Disks = @(foreach ($disk in $disks) {
        $drive = @($diskDrives | Where-Object { $_.Index -eq $disk.Number })
        [ordered]@{
            Number = [int]$disk.Number
            Model = [string]$disk.FriendlyName
            Size = [long]$disk.Size
            Bus = [string]$disk.BusType
            UniqueId = $disk.UniqueId
            Serial = $disk.SerialNumber
            DevicePath = $disk.Path
            LogicalSector = $disk.LogicalSectorSize
            PhysicalSector = $disk.PhysicalSectorSize
            Transport = if ($disk.BusType -eq 'USB' -and $drive.Count -eq 1) { Get-UsbStorageTransport $drive[0].PNPDeviceID } else { $null }
            IsBoot = $disk.IsBoot
            IsSystem = $disk.IsSystem
            IsClustered = $disk.IsClustered
            IsOffline = $disk.IsOffline
            IsReadOnly = $disk.IsReadOnly
            Health = [string]$disk.HealthStatus
            Status = ($disk.OperationalStatus -join ', ')
            Style = [string]$disk.PartitionStyle
            Manufacturer = if ($drive.Count -eq 1) { $drive[0].Manufacturer } else { $null }
            Partitions = @(foreach ($part in $partitions | Where-Object { $_.DiskNumber -eq $disk.Number }) {
                [ordered]@{
                    Number = [int]$part.PartitionNumber
                    Offset = [long]$part.Offset
                    Size = [long]$part.Size
                    Type = [string]$part.Type
                    GptType = if ($part.GptType) { [string]$part.GptType } else { $null }
                    Letter = if ([int][char]$part.DriveLetter -ne 0) { [string]$part.DriveLetter } else { $null }
                }
            })
        }
    })
    PlugAndPlay = @(foreach ($device in $pnp | Where-Object { $_.Present -eq $true }) {
        [ordered]@{
            Name = [string]$device.Name
            Service = [string]$device.Service
            Class = [string]$device.PNPClass
            ProblemCode = $device.ConfigManagerErrorCode
            ReportedByDiskDrive = [bool]($diskDrives | Where-Object { $_.PNPDeviceID -eq $device.PNPDeviceID })
        }
    })
    CriticalDisks = [ordered]@{ WindowsDisk = $windowsDisk; PagingDisks = @($pagingDisks | Sort-Object -Unique); Issues = @($criticalIssues | Sort-Object -Unique) }
    PartitionMounts = @(foreach ($part in $partitions) {
        [ordered]@{
            DiskNumber = [int]$part.DiskNumber
            PartitionNumber = [int]$part.PartitionNumber
            AccessPaths = @($part.AccessPaths | Where-Object { $_ })
        }
    })
    Warnings = @(if ($partitionErrors) { 'Get-Partition: leitura parcial ou indisponível.' }
        if ($diskDriveErrors) { 'Win32_DiskDrive: fonte indisponível.' }
        if ($pnpErrors) { 'Win32_PnPEntity: fonte indisponível.' })
}
$record | ConvertTo-Json -Depth 6 -Compress
