param(
    [ValidateSet('Connect', 'Status', 'Restore')][string]$Action = 'Status',
    [Parameter(Mandatory = $true)][string]$DataDirectory,
    [string]$Adb = 'F:/Software/MuMuPlayer/nx_main/adb.exe',
    [string]$DeviceSerial = '127.0.0.1:16384',
    [switch]$LocalCdn,
    [switch]$ReconnectedDevice,
    [switch]$RecoverLocalOverrides
)

# Only connection plumbing, never account/state seeding or game launching.
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if ([string]::IsNullOrWhiteSpace($DeviceSerial)) {
    throw 'DeviceSerial is empty. Use the exact phone identifier shown by adb devices -l.'
}
if (($ReconnectedDevice -or $RecoverLocalOverrides) -and
    ($Action -ne 'Restore' -or -not $PSBoundParameters.ContainsKey('DeviceSerial'))) {
    throw 'ReconnectedDevice and RecoverLocalOverrides require Restore and an explicit DeviceSerial.'
}
$root = Split-Path -Parent $PSScriptRoot
. (Join-Path $PSScriptRoot 'Use-ProjectCache.ps1')
. (Join-Path $PSScriptRoot 'capture/_mumu-common.ps1')
$DataDirectory = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($DataDirectory)
$markerPath = Join-Path $DataDirectory 'development-scenarios.json'
if (-not (Test-Path -LiteralPath $markerPath)) { throw 'This is not an isolated development directory.' }
$marker = Get-Content -LiteralPath $markerPath -Raw | ConvertFrom-Json
if ($marker.kind -ne 'MFFemulator-isolated-development-only' -or
    -not [string]::Equals([System.IO.Path]::GetFullPath($marker.directory), $DataDirectory, [StringComparison]::OrdinalIgnoreCase)) {
    throw 'Development marker directory does not match.'
}
$statePath = Join-Path $DataDirectory 'device-connection.json'
$deviceConfig = '/sdcard/Android/data/com.netmarble.mherosgb/files/server_info.txt'
$source = Join-Path $root 'research/private/12.4.1/server_info.txt'
$knownHash = 'AE028DD33637B54EE3BAFB5EE103032924761AB012902392330388A397CD98E5'
$deviceCdn = '/sdcard/Android/data/com.netmarble.mherosgb/files/cdn.txt'
$cdnStatePath = Join-Path $DataDirectory 'device-cdn.json'
# 12.4.1 ReadLocalCDNPathFile reads this base before appending DIST/Android/.
$cdnBytes = [Text.Encoding]::ASCII.GetBytes("http://127.0.0.1:18080/mheroesgb/`n")
$sha = [Security.Cryptography.SHA256]::Create()
try { $cdnHash = [BitConverter]::ToString($sha.ComputeHash($cdnBytes)).Replace('-', '') }
finally { $sha.Dispose() }
$DeviceSerial = Resolve-MumuAdbSerial -AdbPath $Adb -DeviceSerial $DeviceSerial

function Invoke-TargetAdb([string[]]$Arguments) {
    Invoke-AdbProcessChecked -AdbPath $Adb -Arguments (@('-s', $DeviceSerial) + $Arguments)
}
function Read-ConnectionStatus {
    $hash = ((Invoke-TargetAdb -Arguments @('shell', "if [ -f $deviceConfig ]; then sha256sum $deviceConfig; else echo absent; fi")) -join '').Trim()
    $reverse = (Invoke-TargetAdb -Arguments @('reverse', '--list')) -join "`n"
    $cdn = ((Invoke-TargetAdb -Arguments @('shell', "if [ -f $deviceCdn ]; then sha256sum $deviceCdn; else echo absent; fi")) -join '').Trim()
    return @{ hash = $hash; reverse = $reverse; cdn = $cdn }
}
function Get-DeviceIdentityHash {
    $identity = ((Invoke-TargetAdb -Arguments @('shell', 'getprop', 'ro.serialno')) -join '').Trim()
    if ([string]::IsNullOrWhiteSpace($identity) -or $identity -eq 'unknown') { return $null }
    $identitySha = [Security.Cryptography.SHA256]::Create()
    try { return [BitConverter]::ToString($identitySha.ComputeHash([Text.Encoding]::UTF8.GetBytes($identity))).Replace('-', '') }
    finally { $identitySha.Dispose() }
}

$current = Read-ConnectionStatus
if ($Action -eq 'Status') {
    [pscustomobject]@{ serial = $DeviceSerial; configHash = $current.hash; reverse = $current.reverse;
        localConfig = $current.hash.StartsWith($knownHash, [StringComparison]::OrdinalIgnoreCase);
        localForward = $current.reverse -match 'tcp:18080\s+tcp:5080';
        cdnHash = $current.cdn; localCdn = $current.cdn.StartsWith($cdnHash, [StringComparison]::OrdinalIgnoreCase) } | ConvertTo-Json
    return
}
if ($Action -eq 'Restore') {
    $hasRecord = Test-Path -LiteralPath $statePath
    $hasCdnRecord = Test-Path -LiteralPath $cdnStatePath
    $cdnOwned = $null
    if ($hasRecord) {
        $owned = Get-Content -LiteralPath $statePath -Raw | ConvertFrom-Json
        if (($owned.serial -ne $DeviceSerial -and -not $ReconnectedDevice) -or $owned.sha256 -ne $knownHash) {
            throw 'Connection ownership does not match.'
        }
        if ($hasCdnRecord) {
            $cdnOwned = Get-Content -LiteralPath $cdnStatePath -Raw | ConvertFrom-Json
            if ($cdnOwned.serial -ne $owned.serial -or $cdnOwned.sha256 -ne $cdnHash) {
                throw 'Device CDN configuration changed; connection settings were not removed.'
            }
        }
        $savedIdentity = $owned.PSObject.Properties['deviceIdentityHash']
        if ($savedIdentity -and $savedIdentity.Value) {
            if ((Get-DeviceIdentityHash) -ne $savedIdentity.Value) {
                throw 'Connected device does not match the saved device identity.'
            }
        }
        elseif ($owned.serial -ne $DeviceSerial -and
            -not $current.hash.StartsWith($knownHash, [StringComparison]::OrdinalIgnoreCase) -and
            -not ($cdnOwned -and $current.cdn.StartsWith($cdnHash, [StringComparison]::OrdinalIgnoreCase))) {
            throw 'Cannot verify the changed device against the old connection record. The record was retained.'
        }
    }
    elseif ($RecoverLocalOverrides) {
        if ($hasCdnRecord) { throw 'A CDN ownership record remains. Review this directory before recovery.' }
        # Missing records can be recovered on an explicitly verified device.
        # The same preflight below rejects foreign files and foreign mappings.
        $owned = @{ createdConfig = $true; createdReverse = $true }
        $cdnOwned = @{ created = $true }
    }
    else { Write-Host "No connection changes owned by this directory (target: $DeviceSerial)."; return }

    # Preflight every owned object before making any restoration changes.
    if ($cdnOwned -and $cdnOwned.created -and $current.cdn -ne 'absent' -and
        -not $current.cdn.StartsWith($cdnHash, [StringComparison]::OrdinalIgnoreCase)) {
        throw 'Device CDN configuration changed; connection settings were not removed.'
    }
    if ($owned.createdConfig -and $current.hash -ne 'absent' -and
        -not $current.hash.StartsWith($knownHash, [StringComparison]::OrdinalIgnoreCase)) {
        throw 'Device configuration changed; connection settings were not removed.'
    }
    if ($owned.createdReverse -and $current.reverse -match '\btcp:18080\b' -and
        $current.reverse -notmatch 'tcp:18080\s+tcp:5080') {
        throw 'ADB forward changed; connection settings were not removed.'
    }
    if ($owned.createdConfig -and $current.hash -ne 'absent') {
        if (-not $current.hash.StartsWith($knownHash, [StringComparison]::OrdinalIgnoreCase)) {
            throw 'Device configuration changed; it was not removed.'
        }
        Invoke-TargetAdb -Arguments @('shell', 'rm', $deviceConfig) | Out-Null
    }
    if ($owned.createdReverse -and $current.reverse -match '\btcp:18080\b') {
        if ($current.reverse -notmatch 'tcp:18080\s+tcp:5080') { throw 'ADB forward changed; it was not removed.' }
        Invoke-TargetAdb -Arguments @('reverse', '--remove', 'tcp:18080') | Out-Null
    }
    if ($cdnOwned) {
        if ($cdnOwned.created -and $current.cdn -ne 'absent') {
            Invoke-TargetAdb -Arguments @('shell', 'rm', $deviceCdn) | Out-Null
        }
        if ($hasCdnRecord) { Remove-Item -LiteralPath $cdnStatePath }
    }
    if ($hasRecord) { Remove-Item -LiteralPath $statePath }
    Write-Host "Local connection settings restored on $DeviceSerial. Fully exit and reopen the game."
    return
}

if (-not (Test-Path -LiteralPath $source) -or (Get-FileHash -LiteralPath $source -Algorithm SHA256).Hash -ne $knownHash) {
    throw 'The previously verified local connection configuration is missing or changed.'
}
if ($current.hash -ne 'absent' -and -not $current.hash.StartsWith($knownHash, [StringComparison]::OrdinalIgnoreCase)) {
    throw 'Existing device configuration is not the verified local one; it was not overwritten.'
}
if ($current.reverse -match '\btcp:18080\b' -and $current.reverse -notmatch 'tcp:18080\s+tcp:5080') {
    throw 'ADB port 18080 is already mapped elsewhere; it was not overwritten.'
}
$cdnOwned = $null
if ($LocalCdn) {
    if ($current.cdn -ne 'absent' -and -not $current.cdn.StartsWith($cdnHash, [StringComparison]::OrdinalIgnoreCase)) {
        throw 'Existing CDN override is different; it was not overwritten.'
    }
    if (Test-Path -LiteralPath $cdnStatePath) {
        $cdnOwned = Get-Content -LiteralPath $cdnStatePath -Raw | ConvertFrom-Json
        if ($cdnOwned.serial -ne $DeviceSerial -or $cdnOwned.sha256 -ne $cdnHash) { throw 'Another device owns this CDN record.' }
    }
    else { $cdnOwned = [pscustomobject]@{ serial = $DeviceSerial; sha256 = $cdnHash; created = ($current.cdn -eq 'absent') } }
}
if (Test-Path -LiteralPath $statePath) {
    $owned = Get-Content -LiteralPath $statePath -Raw | ConvertFrom-Json
    if ($owned.serial -ne $DeviceSerial -or $owned.sha256 -ne $knownHash) { throw 'Another device owns this connection record.' }
    $savedIdentity = $owned.PSObject.Properties['deviceIdentityHash']
    $identity = Get-DeviceIdentityHash
    if ($savedIdentity -and $savedIdentity.Value -and $identity -ne $savedIdentity.Value) {
        throw 'Connected device does not match the saved device identity.'
    }
    if (-not $savedIdentity) { $owned | Add-Member -NotePropertyName deviceIdentityHash -NotePropertyValue $identity }
}
else {
    $owned = [pscustomobject]@{ serial = $DeviceSerial; sha256 = $knownHash;
        deviceIdentityHash = Get-DeviceIdentityHash;
        createdConfig = ($current.hash -eq 'absent');
        createdReverse = ($current.reverse -notmatch 'tcp:18080\s+tcp:5080') }
}
# Ownership precedes mutations, so an interrupted push/forward is recoverable.
$owned | ConvertTo-Json | Set-Content -LiteralPath $statePath -Encoding utf8
if ($cdnOwned) { $cdnOwned | ConvertTo-Json | Set-Content -LiteralPath $cdnStatePath -Encoding utf8 }
if ($current.hash -eq 'absent') { Invoke-TargetAdb -Arguments @('push', $source, $deviceConfig) | Out-Null }
if ($current.reverse -notmatch 'tcp:18080\s+tcp:5080') {
    Invoke-TargetAdb -Arguments @('reverse', 'tcp:18080', 'tcp:5080') | Out-Null
}
if ($LocalCdn -and $current.cdn -eq 'absent') {
    $cdnSource = Join-Path $env:TEMP ('mff-local-cdn-' + [guid]::NewGuid().ToString('N') + '.txt')
    try {
        [IO.File]::WriteAllBytes($cdnSource, $cdnBytes)
        Invoke-TargetAdb -Arguments @('push', $cdnSource, $deviceCdn) | Out-Null
    }
    finally { if (Test-Path -LiteralPath $cdnSource) { Remove-Item -LiteralPath $cdnSource } }
}
$verified = Read-ConnectionStatus
if (-not $verified.hash.StartsWith($knownHash, [StringComparison]::OrdinalIgnoreCase) -or
    $verified.reverse -notmatch 'tcp:18080\s+tcp:5080') { throw 'Local connection verification failed; ownership record was retained.' }
if ($LocalCdn -and -not $verified.cdn.StartsWith($cdnHash, [StringComparison]::OrdinalIgnoreCase)) {
    throw 'Local CDN verification failed; ownership record was retained.'
}
Write-Host 'Verified device localhost:18080 -> PC localhost:5080. Fully exit and reopen the game.'
