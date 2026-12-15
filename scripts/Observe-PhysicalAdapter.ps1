[CmdletBinding()]
param(
    [ValidateRange(0,1800)][int]$Seconds = 0,
    [switch]$HoldCurrentUsb,
    [Parameter(Mandatory)][string]$OutputPath
)
$ErrorActionPreference = 'Stop'
function Hash-Identity([string]$value) {
    if ([string]::IsNullOrWhiteSpace($value)) { return $null }
    $sha = [Security.Cryptography.SHA256]::Create()
    try { [BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($value.Trim().ToUpperInvariant()))).Replace('-','') }
    finally { $sha.Dispose() }
}
$held = $null
$lost = $false
if ($HoldCurrentUsb) {
    $usb = @(Get-Disk | Where-Object { $_.BusType -eq 'USB' -and !$_.IsBoot -and !$_.IsSystem })
    if ($usb.Count -ne 1 -or $usb[0].Path -notmatch '^\\\\\?\\[^\\]+#\{53f56307-b6bf-11d0-94f2-00a0c91efb8b\}$') {
        throw 'Conecte apenas um SSD USB de teste com interface PnP verificável.'
    }
    if (!('MasterDeploy.AdapterReadProbe' -as [type])) {
        Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace MasterDeploy
{
    public static class AdapterReadProbe
    {
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern SafeFileHandle CreateFile(string path, uint access, uint share, IntPtr security,
            uint disposition, uint flags, IntPtr template);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool DeviceIoControl(SafeFileHandle handle, uint code, IntPtr input,
            uint inputSize, byte[] answer, int capacity, out int read, IntPtr overlapped);
    }
}
"@
    }
    $held = [MasterDeploy.AdapterReadProbe]::CreateFile($usb[0].Path, 0, 7, [IntPtr]::Zero, 3, 0, [IntPtr]::Zero)
    if ($held.IsInvalid) {
        $code = [Runtime.InteropServices.Marshal]::GetLastWin32Error()
        $held.Dispose()
        throw [ComponentModel.Win32Exception]::new($code)
    }
}
try {
$events = [Collections.Generic.List[object]]::new()
$clock = [Diagnostics.Stopwatch]::StartNew()
$last = $null
do {
    $disks = @(Get-Disk | Sort-Object Number)
    $devices = @(Get-CimInstance Win32_DiskDrive)
    $data = @(foreach ($disk in $disks) {
        $bridge = $null
        $node = ($devices | Where-Object Index -eq $disk.Number | Select-Object -First 1).PNPDeviceID
        $deviceId = $node
        if ($disk.BusType -eq 'USB') {
            for ($depth = 0; $node -and $depth -lt 12; $depth++) {
                if ($node -match '^USB\\VID_[^&]+&PID_[^\\]+\\(.+)$' -and $node -notmatch '&MI_[0-9A-F]{2}\\') {
                    $bridge = $node
                    break
                }
                $parent = Get-PnpDeviceProperty -InstanceId $node -KeyName 'DEVPKEY_Device_Parent' -ErrorAction SilentlyContinue
                $node = $parent.Data
            }
        }
        $serial = ("$($disk.SerialNumber)").Trim()
        $bridgeSerial = if ($bridge) { ($bridge -split '\\')[-1] }
        $storageHash = Hash-Identity $serial
        $bridgeHash = Hash-Identity $bridgeSerial
        $port = if ($bridge) {
            (Get-PnpDeviceProperty -InstanceId $bridge -KeyName 'DEVPKEY_Device_LocationPaths' -ErrorAction SilentlyContinue).Data
        }
        [ordered]@{
            NumberObserved = $disk.Number
            Model = $disk.FriendlyName.Trim()
            Bus = [string]$disk.BusType
            Capacity = $disk.Size
            LogicalSector = $disk.LogicalSectorSize
            PhysicalSector = $disk.PhysicalSectorSize
            Boot = $disk.IsBoot
            System = $disk.IsSystem
            SerialSuffix = $(if ($serial.Length -ge 4) { $serial.Substring($serial.Length - 4) })
            StorageSerialHash = $storageHash
            UniqueIdHash = Hash-Identity $disk.UniqueId
            PnpInstanceHash = Hash-Identity $deviceId
            UsbBridgeHash = Hash-Identity $bridge
            UsbVidPid = $(if ($bridge) { [regex]::Match($bridge, 'VID_[0-9A-F]{4}&PID_[0-9A-F]{4}', 'IgnoreCase').Value })
            UsbLocationHash = Hash-Identity (($port | Sort-Object) -join '|')
            UsbSerialEndsInStorageSerial = $(if ($bridgeSerial -and $serial) { $bridgeSerial.EndsWith($serial, [StringComparison]::OrdinalIgnoreCase) })
            UsbSerialHash = $bridgeHash
            SameSerialAsUsbBridge = $(if ($bridgeHash -and $storageHash) { $bridgeHash -eq $storageHash })
        }
    })
    $witness = $null
    if ($held) {
        $answer = [byte[]]::new(12)
        [int]$count = 0
        $ok = [MasterDeploy.AdapterReadProbe]::DeviceIoControl($held, 0x002d1080, [IntPtr]::Zero, 0, $answer, $answer.Length, [ref]$count, [IntPtr]::Zero)
        $nativeError = if (!$ok) { [Runtime.InteropServices.Marshal]::GetLastWin32Error() }
        $number = if ($ok -and $count -eq 12 -and [BitConverter]::ToUInt32($answer, 0) -eq 7) {
            [BitConverter]::ToInt32($answer, 4)
        }
        if ($null -eq $number -or $number -ne $usb[0].Number) { $lost = $true }
        $witness = [ordered]@{ OriginalNumber = $usb[0].Number; ReturnedNumber = $number; NativeError = $nativeError; LossObserved = $lost }
    }
    $key = ConvertTo-Json -InputObject @($data, $witness) -Depth 4 -Compress
    if ($last -ne $key) {
        $events.Add([ordered]@{ Observed = [DateTimeOffset]::Now; Disks = $data; HeldHandle = $witness })
        $evidence = [ordered]@{ ReadOnly = $true; Events = $events.ToArray() }
        $evidence | ConvertTo-Json -Depth 7 | Set-Content -LiteralPath $OutputPath -Encoding UTF8
        $last = $key
    }
    if ($clock.Elapsed.TotalSeconds -lt $Seconds) { Start-Sleep -Seconds 1 }
} while ($clock.Elapsed.TotalSeconds -lt $Seconds)
} finally { if ($held) { $held.Dispose() } }
