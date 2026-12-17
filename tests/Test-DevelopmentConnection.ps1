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
    if ($command -eq 'devices -l') { return @("List of devices attached", "127.0.0.1:16384 device product:test") }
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
    Write-Host ('PowerShell ' + $PSVersionTable.PSVersion + ': 12 offline connection checks passed.')
}
finally {
    foreach ($name in @('development-scenarios.json','device-connection.json','device-cdn.json')) {
        $path = Join-Path $directory $name
        if (Microsoft.PowerShell.Management\Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path }
    }
    Remove-Item -LiteralPath $directory
}
