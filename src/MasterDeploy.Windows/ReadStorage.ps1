$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
$ProgressPreference = 'SilentlyContinue'
$WarningPreference = 'SilentlyContinue'

$disks = @(Get-Disk)
$partitions = @(Get-Partition -ErrorAction SilentlyContinue -ErrorVariable partitionErrors)
$diskDrives = @(Get-CimInstance -ClassName Win32_DiskDrive -ErrorAction SilentlyContinue -ErrorVariable diskDriveErrors)
$pnp = @(Get-CimInstance -ClassName Win32_PnPEntity -Filter "Service='UASPStor' OR Service='USBSTOR' OR PNPClass='DiskDrive'" -ErrorAction SilentlyContinue -ErrorVariable pnpErrors)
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
    Warnings = @(if ($partitionErrors) { 'Get-Partition: leitura parcial ou indisponível.' }
        if ($diskDriveErrors) { 'Win32_DiskDrive: fonte indisponível.' }
        if ($pnpErrors) { 'Win32_PnPEntity: fonte indisponível.' })
}
$record | ConvertTo-Json -Depth 6 -Compress
