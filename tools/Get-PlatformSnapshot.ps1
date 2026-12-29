#requires -Version 5.1
<#
.SYNOPSIS
  Offline, read-only inventory for TayaGioc feasibility tests. Emits JSON to stdout.
.DESCRIPTION
  No drivers, WMI methods, log contents, serial numbers, device IDs or web calls.
  A non-empty result means only that a query returned data. No write capability
  is inferred, including when an OEM publishes overclocking classes.
#>
[CmdletBinding()]
param(
    [switch] $IncludeLenovoMetadata,
    [switch] $IncludeAmdMetadata
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if ($env:OS -ne 'Windows_NT') { throw 'Windows is required.' }

function Get-InventorySection {
    param([scriptblock] $Query)
    try {
        $rows = @(& $Query)
        $state = if ($rows.Count) { 'observed' } else { 'empty' }
        [ordered]@{ status = $state; data = $rows }
    } catch {
        $code = if ($_.Exception -is [Microsoft.Management.Infrastructure.CimException]) {
            $_.Exception.NativeErrorCode.ToString()
        } else {
            $_.Exception.GetType().Name
        }
        [ordered]@{ status = 'error'; reason = $code; data = @() }
    }
}

function Get-InventoryFields {
    param([string] $ClassName, [string[]] $Fields, [string] $Namespace = 'root/cimv2')
    Get-CimInstance -Namespace $Namespace -ClassName $ClassName -Property $Fields -OperationTimeoutSec 5 |
        ForEach-Object {
            $row = [ordered]@{}
            foreach ($key in $Fields) {
                $value = $_.$key
                if ($value -is [string]) { $value = $value.Trim() }
                $row[$key] = $value
            }
            $row
        }
}

$snapshot = [ordered]@{
    schemaVersion = 1
    hardwareWrites = 'not_evaluated'
    os = Get-InventorySection {
        Get-InventoryFields Win32_OperatingSystem Caption,BuildNumber,OSArchitecture
    }
    cpu = Get-InventorySection {
        Get-InventoryFields Win32_Processor Name,SocketDesignation,NumberOfCores,NumberOfLogicalProcessors
    }
    board = Get-InventorySection {
        Get-InventoryFields Win32_BaseBoard Manufacturer,Product
    }
    firmware = Get-InventorySection {
        Get-InventoryFields Win32_BIOS SMBIOSBIOSVersion
    }
    memory = Get-InventorySection {
        Get-InventoryFields Win32_PhysicalMemory Capacity,ConfiguredClockSpeed,SMBIOSMemoryType
    }
    power = Get-InventorySection {
        # Do not include names of user-defined power schemes.
        Get-InventoryFields Win32_PowerPlan IsActive 'root/cimv2/power'
    }
    whea = Get-InventorySection {
        (Get-WinEvent -ListProvider 'Microsoft-Windows-WHEA-Logger').Name
    }
}

if ($IncludeAmdMetadata) {
    # No Invoke-CimMethod. A WMI class, or even an active instance, cannot
    # establish that firmware options are writable on the installed board.
    $snapshot['amd'] = [ordered]@{
        acpiDefinition = Get-InventorySection {
            $class = Get-CimClass -Namespace root/wmi -ClassName AMD_ACPI -OperationTimeoutSec 5
            [ordered]@{
                name = $class.CimClassName
                propertyCount = @($class.CimClassProperties).Count
                methodCount = @($class.CimClassMethods).Count
            }
        }
        acpiInstances = Get-InventorySection {
            Get-InventoryFields AMD_ACPI Active 'root/wmi'
        }
        # BankLabel and DeviceLocator must be considered together. These are
        # firmware-reported fields, not SPD contents or live voltage readings.
        dimmInventory = Get-InventorySection {
            Get-InventoryFields Win32_PhysicalMemory BankLabel,DeviceLocator,Manufacturer,PartNumber,Capacity,SMBIOSMemoryType,Speed,ConfiguredClockSpeed,ConfiguredVoltage
        }
    }
}

if ($IncludeLenovoMetadata) {
    $snapshot['lenovo'] = [ordered]@{}
    foreach ($class in 'LENOVO_CPU_OVERCLOCKING_DATA','LENOVO_GAMEZONE_CPU_OC_DATA','LENOVO_MEMORY_OC_DATA') {
        $snapshot.lenovo[$class] = [ordered]@{
            definition = Get-InventorySection {
                (Get-CimClass -Namespace root/wmi -ClassName $class -OperationTimeoutSec 5).CimClassName
            }
            instances = Get-InventorySection {
                Get-InventoryFields $class Active 'root/wmi'
            }
        }
    }
}

$snapshot | ConvertTo-Json -Depth 8
