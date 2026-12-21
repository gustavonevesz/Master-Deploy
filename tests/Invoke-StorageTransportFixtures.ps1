$ErrorActionPreference = 'Stop'
$path = Join-Path $PSScriptRoot '../src/MasterDeploy.Windows/ReadStorage.ps1'
$tokens = $null; $errors = $null
$ast = [Management.Automation.Language.Parser]::ParseFile($path, [ref]$tokens, [ref]$errors)
if ($errors.Count) { throw 'Storage inventory script has syntax errors.' }
$definition = $ast.Find({ param($node) $node -is [Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq 'Get-UsbStorageTransport' }, $true)
if (!$definition) { throw 'Transport discovery function missing.' }
. ([scriptblock]::Create($definition.Extent.Text))

$nodes = @{
    'disk-a' = @('disk', 'bridge-a'); 'bridge-a' = @('UASPStor', '')
    'disk-b' = @('disk', 'bridge-b'); 'bridge-b' = @('USBSTOR', '')
    'disk-c' = @('disk', 'cycle'); 'cycle' = @('other', 'disk-c')
}
function Get-PnpDeviceProperty {
    param($InstanceId, $KeyName, $ErrorAction)
    if (!$nodes.ContainsKey($InstanceId)) { throw 'Fixture device unavailable.' }
    [pscustomobject]@{ KeyName = 'DEVPKEY_Device_Service'; Data = $nodes[$InstanceId][0] }
    [pscustomobject]@{ KeyName = 'DEVPKEY_Device_Parent'; Data = $nodes[$InstanceId][1] }
}

if ((Get-UsbStorageTransport 'disk-a') -ne 'UASP' -or (Get-UsbStorageTransport 'disk-b') -ne 'BOT') { throw 'Transport was attributed to the wrong disk.' }
if ((Get-UsbStorageTransport 'disk-c') -or (Get-UsbStorageTransport 'missing')) { throw 'Unconfirmed transport was inferred.' }
'USB transport ancestry fixtures passed.'
