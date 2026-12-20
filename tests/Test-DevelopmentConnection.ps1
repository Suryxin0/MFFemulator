# Simulated ADB only; no real device, network or private configuration is used.
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '../tools/Use-ProjectCache.ps1')
$scriptPath = Join-Path $PSScriptRoot '../tools/Set-DevelopmentConnection.ps1'
$errors = $null; $tokens = $null
$null = [System.Management.Automation.Language.Parser]::ParseFile($scriptPath, [ref]$tokens, [ref]$errors)
if ($errors.Count -ne 0) { throw 'Connection script does not parse.' }
$global:MffConnectionHash = 'absent'
$global:MffConnectionReverse = ''
$global:MffCdnHash = 'absent'
$global:MffConnectionSerial = '127.0.0.1:16384'
$global:MffDeviceIdentity = 'simulated-device'
$sha = [Security.Cryptography.SHA256]::Create()
try { $global:MffKnownCdnHash = [BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::ASCII.GetBytes("http://127.0.0.1:18080/mheroesgb/`n"))).Replace('-', '') }
finally { $sha.Dispose() }
$global:MffConnectionCalls = New-Object 'System.Collections.Generic.List[string]'
$global:MffKnownHash = 'AE028DD33637B54EE3BAFB5EE103032924761AB012902392330388A397CD98E5'
function Test-Path {
    param([string]$LiteralPath)
    if ($LiteralPath -like '*research*private*server_info.txt') { return $true }
    return Microsoft.PowerShell.Management\Test-Path -LiteralPath $LiteralPath
}
function Get-FileHash { param([string]$LiteralPath, [string]$Algorithm) return @{ Hash = $global:MffKnownHash } }
function Fake-Adb {
    $global:LASTEXITCODE = 0
    $command = $args -join ' '; $global:MffConnectionCalls.Add($command)
    if ($command -eq 'devices -l') { return @("List of devices attached", "$global:MffConnectionSerial device product:test") }
    if ($command -match 'shell getprop ro.serialno') { return $global:MffDeviceIdentity }
    if ($command -match 'sha256sum' -and $command -match 'cdn.txt') { return $global:MffCdnHash }
    if ($command -match 'sha256sum') { return $global:MffConnectionHash }
    if ($command -match 'reverse --list') { return $global:MffConnectionReverse }
    if ($command -match ' push ' -and $command -match 'cdn.txt') { $global:MffCdnHash = $global:MffKnownCdnHash + ' file'; return }
    if ($command -match ' push ') { $global:MffConnectionHash = $global:MffKnownHash + ' file'; return }
    if ($command -match 'reverse --remove') { $global:MffConnectionReverse = ''; return }
    if ($command -match 'reverse tcp:18080 tcp:5080') { $global:MffConnectionReverse = 'test tcp:18080 tcp:5080'; return }
    if ($command -match 'shell rm ' -and $command -match 'cdn.txt') { $global:MffCdnHash = 'absent'; return }
    if ($command -match 'shell rm ') { $global:MffConnectionHash = 'absent'; return }
}
$directory = Join-Path ([System.IO.Path]::GetTempPath()) ('mff-connection-' + [guid]::NewGuid().ToString('N'))
[System.IO.Directory]::CreateDirectory($directory) | Out-Null
@{kind='MFFemulator-isolated-development-only';directory=$directory} | ConvertTo-Json |
    Set-Content -LiteralPath (Join-Path $directory 'development-scenarios.json')
try {
    & $scriptPath -Action Connect -DataDirectory $directory -Adb Fake-Adb
    if ($global:MffConnectionHash -eq 'absent' -or $global:MffConnectionReverse -eq '') { throw 'Missing connection changes.' }
    $count = $global:MffConnectionCalls.Count
    & $scriptPath -Action Connect -DataDirectory $directory -Adb Fake-Adb
    if (@($global:MffConnectionCalls | Select-Object -Skip $count | Where-Object { $_ -match ' push |reverse tcp:' }).Count -gt 0) {
        throw 'Idempotent connection performed unnecessary changes.'
    }
    & $scriptPath -Action Restore -DataDirectory $directory -Adb Fake-Adb
    if ($global:MffConnectionHash -ne 'absent' -or $global:MffConnectionReverse -ne '') { throw 'Owned connection was not restored.' }
    $global:MffConnectionHash = 'FOREIGN file'; $count = $global:MffConnectionCalls.Count; $failed = $false
    try { & $scriptPath -Action Connect -DataDirectory $directory -Adb Fake-Adb } catch { $failed = $true }
    if (-not $failed -or @($global:MffConnectionCalls | Select-Object -Skip $count | Where-Object { $_ -match ' push |shell rm|reverse tcp:' }).Count -gt 0) {
        throw 'Foreign configuration was modified.'
    }
    $global:MffConnectionHash = $global:MffKnownHash + ' file'; $global:MffConnectionReverse = 'test tcp:18080 tcp:5080'
    & $scriptPath -Action Connect -DataDirectory $directory -Adb Fake-Adb
    & $scriptPath -Action Restore -DataDirectory $directory -Adb Fake-Adb
    if ($global:MffConnectionHash -eq 'absent' -or $global:MffConnectionReverse -eq '') { throw 'Pre-existing local connection was removed.' }
    & $scriptPath -Action Connect -LocalCdn -DataDirectory $directory -Adb Fake-Adb
    if ($global:MffCdnHash -eq 'absent') { throw 'CDN override was not configured.' }
    $count = $global:MffConnectionCalls.Count
    & $scriptPath -Action Connect -LocalCdn -DataDirectory $directory -Adb Fake-Adb
    if (@($global:MffConnectionCalls | Select-Object -Skip $count | Where-Object { $_ -match ' push |reverse tcp:' }).Count -gt 0) {
        throw 'Idempotent CDN connection performed unnecessary changes.'
    }
    $global:MffCdnHash = 'FOREIGN file'; $count = $global:MffConnectionCalls.Count; $failed = $false
    try { & $scriptPath -Action Restore -DataDirectory $directory -Adb Fake-Adb } catch { $failed = $true }
    if (-not $failed -or @($global:MffConnectionCalls | Select-Object -Skip $count | Where-Object { $_ -match 'shell rm|reverse --remove' }).Count -gt 0) {
        throw 'Restore changed settings before detecting foreign CDN configuration.'
    }
    $count = $global:MffConnectionCalls.Count; $failed = $false
    try { & $scriptPath -Action Connect -LocalCdn -DataDirectory $directory -Adb Fake-Adb } catch { $failed = $true }
    if (-not $failed -or @($global:MffConnectionCalls | Select-Object -Skip $count | Where-Object { $_ -match ' push |shell rm|reverse tcp:' }).Count -gt 0) {
        throw 'Foreign CDN configuration was modified.'
    }
    $global:MffCdnHash = $global:MffKnownCdnHash + ' file'
    & $scriptPath -Action Restore -DataDirectory $directory -Adb Fake-Adb
    if ($global:MffCdnHash -ne 'absent' -or $global:MffConnectionHash -eq 'absent' -or $global:MffConnectionReverse -eq '') {
        throw 'CDN ownership restoration changed pre-existing connection settings.'
    }
    $global:MffCdnHash = $global:MffKnownCdnHash + ' file'
    & $scriptPath -Action Connect -LocalCdn -DataDirectory $directory -Adb Fake-Adb
    & $scriptPath -Action Restore -DataDirectory $directory -Adb Fake-Adb
    if ($global:MffCdnHash -eq 'absent') { throw 'Pre-existing matching CDN override was removed.' }
    $global:MffConnectionHash = 'absent'
    $global:MffConnectionReverse = ''
    $global:MffCdnHash = 'absent'
    & $scriptPath -Action Connect -LocalCdn -DataDirectory $directory -Adb Fake-Adb
    $global:MffConnectionReverse = ''
    $global:MffConnectionSerial = '192.168.1.16:39069'
    $statePath = Join-Path $directory 'device-connection.json'
    $cdnStatePath = Join-Path $directory 'device-cdn.json'
    $count = $global:MffConnectionCalls.Count
    $failed = $false
    try { & $scriptPath -Action Restore -ReconnectedDevice -DataDirectory $directory -Adb Fake-Adb -DeviceSerial '' }
    catch { $failed = $_.Exception.Message -like 'DeviceSerial is empty*' }
    if (-not $failed -or $global:MffConnectionCalls.Count -ne $count -or
        -not [IO.File]::Exists($statePath) -or -not [IO.File]::Exists($cdnStatePath)) {
        throw 'An empty explicit device must fail before selecting or changing a target.'
    }
    $failed = $false
    try {
        & $scriptPath -Action Restore -DataDirectory $directory -Adb Fake-Adb -DeviceSerial $global:MffConnectionSerial
    }
    catch { $failed = $_.Exception.Message -eq 'Connection ownership does not match.' }
    if (-not $failed -or $global:MffConnectionHash -eq 'absent' -or $global:MffCdnHash -eq 'absent') {
        throw 'A changed ADB address must be explicitly selected for restore.'
    }

    $global:MffCdnHash = 'FOREIGN file'
    $failed = $false
    try {
        & $scriptPath -Action Restore -ReconnectedDevice -DataDirectory $directory -Adb Fake-Adb -DeviceSerial $global:MffConnectionSerial
    }
    catch { $failed = $_.Exception.Message -like 'Device CDN configuration changed*' }
    if (-not $failed -or $global:MffConnectionHash -eq 'absent' -or $global:MffCdnHash -ne 'FOREIGN file') {
        throw 'Reconnected restore modified a device with mismatching settings.'
    }

    $global:MffCdnHash = $global:MffKnownCdnHash + ' file'
    $global:MffDeviceIdentity = 'different-device'
    $failed = $false
    try { & $scriptPath -Action Restore -ReconnectedDevice -DataDirectory $directory -Adb Fake-Adb -DeviceSerial $global:MffConnectionSerial }
    catch { $failed = $_.Exception.Message -like 'Connected device does not match*' }
    if (-not $failed -or $global:MffConnectionHash -eq 'absent' -or
        -not [IO.File]::Exists($statePath)) {
        throw 'A different device was accepted as the original.'
    }
    $global:MffDeviceIdentity = 'simulated-device'
    $count = $global:MffConnectionCalls.Count
    & $scriptPath -Action Restore -ReconnectedDevice -DataDirectory $directory -Adb Fake-Adb -DeviceSerial $global:MffConnectionSerial
    if ($global:MffConnectionHash -ne 'absent' -or $global:MffCdnHash -ne 'absent' -or
        (Microsoft.PowerShell.Management\Test-Path -LiteralPath (Join-Path $directory 'device-connection.json')) -or
        (Microsoft.PowerShell.Management\Test-Path -LiteralPath (Join-Path $directory 'device-cdn.json')) -or
        @($global:MffConnectionCalls | Select-Object -Skip $count | Where-Object { $_ -match 'reverse --remove' }).Count -gt 0) {
        throw 'Reconnected restore did not clear the overrides and records with the reverse already gone.'
    }
    & $scriptPath -Action Connect -LocalCdn -DataDirectory $directory -Adb Fake-Adb -DeviceSerial $global:MffConnectionSerial
    & $scriptPath -Action Restore -DataDirectory $directory -Adb Fake-Adb -DeviceSerial $global:MffConnectionSerial
    if ($global:MffConnectionHash -ne 'absent' -or $global:MffCdnHash -ne 'absent' -or $global:MffConnectionReverse -ne '') {
        throw 'Reconnecting after restore did not persist ownership under the new address.'
    }
    $global:MffConnectionSerial = 'adb-test._adb-tls-connect._tcp'
    $global:MffConnectionHash = $global:MffKnownHash + ' file'
    $global:MffCdnHash = 'FOREIGN file'
    $global:MffConnectionReverse = 'test tcp:18080 tcp:5080'
    $failed = $false
    try { & $scriptPath -Action Restore -RecoverLocalOverrides -DataDirectory $directory -Adb Fake-Adb -DeviceSerial $global:MffConnectionSerial }
    catch { $failed = $_.Exception.Message -like 'Device CDN configuration changed*' }
    if (-not $failed -or $global:MffConnectionHash -eq 'absent' -or $global:MffConnectionReverse -eq '') {
        throw 'Recovery changed the device before detecting a foreign CDN file.'
    }
    $global:MffCdnHash = $global:MffKnownCdnHash + ' file'
    & $scriptPath -Action Restore -RecoverLocalOverrides -DataDirectory $directory -Adb Fake-Adb -DeviceSerial $global:MffConnectionSerial
    if ($global:MffConnectionHash -ne 'absent' -or $global:MffCdnHash -ne 'absent' -or $global:MffConnectionReverse -ne '') {
        throw 'Recovery did not clear all matching overrides on the explicitly selected device.'
    }
    @{
        serial = '192.168.1.16:39069'; sha256 = $global:MffKnownHash; createdConfig = $true; createdReverse = $true
    } | ConvertTo-Json | Set-Content -LiteralPath $statePath
    $failed = $false
    try { & $scriptPath -Action Restore -ReconnectedDevice -DataDirectory $directory -Adb Fake-Adb -DeviceSerial $global:MffConnectionSerial }
    catch { $failed = $_.Exception.Message -like 'Cannot verify the changed device*' }
    if (-not $failed -or -not [IO.File]::Exists($statePath)) {
        throw 'An unverified device removed a legacy connection record.'
    }
    $global:MffConnectionHash = $global:MffKnownHash + ' file'
    & $scriptPath -Action Restore -ReconnectedDevice -DataDirectory $directory -Adb Fake-Adb -DeviceSerial $global:MffConnectionSerial
    if ($global:MffConnectionHash -ne 'absent' -or [IO.File]::Exists($statePath)) {
        throw 'A verified legacy connection record did not restore successfully.'
    }
    # Set-Location can differ from the process working directory in Windows PowerShell.
    $processDirectory = [Environment]::CurrentDirectory
    Push-Location (Split-Path -Parent $directory)
    try {
        [Environment]::CurrentDirectory = $PSScriptRoot
        $relativeDirectory = Join-Path '.' (Split-Path -Leaf $directory)
        $status = & $scriptPath -Action Status -DataDirectory $relativeDirectory -Adb Fake-Adb -DeviceSerial $global:MffConnectionSerial |
            ConvertFrom-Json
        if ($status.serial -ne $global:MffConnectionSerial) { throw 'Relative path did not resolve against the PowerShell location.' }
    }
    finally {
        [Environment]::CurrentDirectory = $processDirectory
        Pop-Location
    }
    Write-Host ('PowerShell ' + $PSVersionTable.PSVersion + ': 23 offline connection checks passed.')
}
finally {
    foreach ($name in @('development-scenarios.json','device-connection.json','device-cdn.json')) {
        $path = Join-Path $directory $name
        if (Microsoft.PowerShell.Management\Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path }
    }
    Remove-Item -LiteralPath $directory
}
