# BlueGate 0.1 - reversible Bluetooth Classic audio profile test for Windows 11.
# Run Block / Restore from an elevated Windows PowerShell (5.1) prompt.
[CmdletBinding()]
param(
    [ValidateSet('List','Block','Restore','Menu')][string]$Action = 'List',
    [Guid]$ContainerId = [Guid]::Empty
)
$ErrorActionPreference = 'Stop'
$stateDir = Join-Path $env:LOCALAPPDATA 'BlueGate\Recovery'

function Get-ProblemCode([string]$Id) {
    [int](Get-PnpDeviceProperty -InstanceId $Id -KeyName 'DEVPKEY_Device_ProblemCode' -ErrorAction Stop).Data
}
function Test-BluetoothMediaId([string]$Id) {
    $Id -match '^(BTHENUM|BTHHFENUM)\\'
}
function Get-AudioProfiles {
    foreach ($device in @(Get-PnpDevice -Class MEDIA)) {
        if (-not (Test-BluetoothMediaId $device.InstanceId)) { continue }
        try {
            $cid = [Guid](Get-PnpDeviceProperty -InstanceId $device.InstanceId -KeyName 'DEVPKEY_Device_ContainerId' -ErrorAction Stop).Data
            if ($cid -eq [Guid]::Empty) { continue }
            $code = Get-ProblemCode $device.InstanceId
            [pscustomobject]@{
                Name = $device.FriendlyName
                ContainerId = $cid
                ProblemCode = $code
                InstanceId = $device.InstanceId
            }
        } catch { Write-Warning "Skipped $($device.InstanceId): $($_.Exception.Message)" }
    }
}
function Restore-Profiles([string]$Path) {
    $record = Get-Content -LiteralPath $Path -Raw | ConvertFrom-Json
    if ([Guid]$record.ContainerId -ne $ContainerId) { throw 'Recovery container mismatch.' }
    $failed = @()
    foreach ($id in @($record.InstanceIds)) {
        try {
            if (-not (Test-BluetoothMediaId $id)) { throw 'Not a Bluetooth media node.' }
            $node = Get-PnpDevice -InstanceId $id -ErrorAction Stop
            $cid = [Guid](Get-PnpDeviceProperty -InstanceId $id -KeyName 'DEVPKEY_Device_ContainerId').Data
            if ($node.Class -ne 'MEDIA' -or $cid -ne $ContainerId) { throw 'Device no longer matches recovery record.' }
            if ((Get-ProblemCode $id) -eq 22) {
                Enable-PnpDevice -InstanceId $id -Confirm:$false -ErrorAction Stop | Out-Null
            }
            if ((Get-ProblemCode $id) -eq 22) { throw 'Device remains disabled.' }
            Write-Host "Restored: $id"
        } catch {
            $failed += $id
            Write-Warning "Restore failed for $id : $($_.Exception.Message)"
        }
    }
    if ($failed.Count -gt 0) { throw "Recovery file retained: $Path" }
    Remove-Item -LiteralPath $Path -ErrorAction Stop
}

if ($Action -eq 'Menu') {
    while ($true) {
        Write-Host "`nBlueGate 0.1 - experimental Bluetooth audio test"
        $profiles = @(Get-AudioProfiles)
        $groups = @($profiles | Group-Object ContainerId | Sort-Object Name)
        $ids = @($groups | ForEach-Object Name)
        if (Test-Path -LiteralPath $stateDir) {
            $ids += @(Get-ChildItem -LiteralPath $stateDir -Filter '*.json' -File | ForEach-Object BaseName)
        }
        $ids = @($ids | Sort-Object -Unique)
        for ($i = 0; $i -lt $ids.Count; $i++) {
            $id = $ids[$i]
            $names = @($profiles | Where-Object { $_.ContainerId.ToString() -eq $id } | ForEach-Object Name | Sort-Object -Unique)
            $status = if (Test-Path -LiteralPath (Join-Path $stateDir "$id.json")) { 'Recovery available' } else { 'Not blocked by BlueGate' }
            if ($names.Count -eq 0) { $names = @('Device not currently detected') }
            Write-Host "$($i + 1). $($names -join ', ') [$status] ($id)"
        }
        Write-Host 'R = Refresh; Q = Quit (does not restore disabled profiles)'
        $answer = Read-Host 'Select device number'
        if ($answer -eq 'Q') { return }
        if ($answer -eq 'R') { continue }
        $number = 0
        if (-not [int]::TryParse($answer, [ref]$number) -or $number -lt 1 -or $number -gt $ids.Count) { continue }
        $selected = [Guid]$ids[$number - 1]
        $verb = if (Test-Path -LiteralPath (Join-Path $stateDir "$selected.json")) { 'Restore' } else { 'Block' }
        if ((Read-Host "$verb selected audio profiles? [y/N]") -ne 'y') { continue }
        try {
            & $PSCommandPath -Action $verb -ContainerId $selected
        } catch { Write-Warning $_.Exception.Message }
        Read-Host 'Press Enter to continue' | Out-Null
    }
}

if ($Action -eq 'List') {
    $profiles = @(Get-AudioProfiles)
    if ($profiles.Count -eq 0) { Write-Warning 'No supported Classic Bluetooth MEDIA nodes found.'; return }
    $profiles | Sort-Object ContainerId,Name | Format-List Name,ContainerId,ProblemCode,InstanceId
    Write-Host 'ProblemCode 0 = OK; 22 = disabled; other values = not eligible for this test.'
    return
}
if ($ContainerId -eq [Guid]::Empty) { throw 'Specify -ContainerId from List.' }
$principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) { throw 'Open Windows PowerShell as administrator.' }
$path = Join-Path $stateDir "$ContainerId.json"
if ($Action -eq 'Restore') {
    if (-not (Test-Path -LiteralPath $path)) { throw "No recovery file: $path" }
    Restore-Profiles $path
    return
}
if (Test-Path -LiteralPath $path) { throw 'A recovery record already exists. Restore first.' }
$targets = @(Get-AudioProfiles | Where-Object { $_.ContainerId -eq $ContainerId -and $_.ProblemCode -eq 0 })
if ($targets.Count -eq 0) { throw 'No enabled supported media profiles in this container. Connect the headset first and run List again.' }
$targets | Format-List Name,ContainerId,InstanceId
New-Item -ItemType Directory -Path $stateDir -Force | Out-Null
# Save the recovery record before touching any devices, including in case of interruption.
$record = [pscustomobject]@{ ContainerId = $ContainerId.ToString(); InstanceIds = @($targets | ForEach-Object InstanceId) }
$record | ConvertTo-Json -Depth 3 | Set-Content -LiteralPath $path -Encoding UTF8
try {
    foreach ($target in $targets) {
        Disable-PnpDevice -InstanceId $target.InstanceId -Confirm:$false -ErrorAction Stop | Out-Null
        if ((Get-ProblemCode $target.InstanceId) -ne 22) { throw "Disable not confirmed: $($target.InstanceId)" }
        Write-Host "Disabled: $($target.Name)"
    }
    Write-Host "Audio profile nodes disabled. Test physical Bluetooth reconnect separately. Recovery: $path"
} catch {
    Write-Warning "Block failed: $($_.Exception.Message). Attempting rollback."
    Restore-Profiles $path
    throw
}
