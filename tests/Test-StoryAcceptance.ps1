# Offline checks: load only helper function ASTs; never run the launcher body,
# ADB, dotnet, a server, or a device command.
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '../tools/Use-ProjectCache.ps1')
# Windows PowerShell 5.1 reads BOM-less scripts using the system code page.
# Enforce the encoding contract even when this test runs under PowerShell 7.
foreach ($relativePath in @('../tools/Start-StoryAcceptance.ps1',
    '../tools/Use-ProjectCache.ps1', '../tools/capture/_mumu-common.ps1')) {
    $bytes = [System.IO.File]::ReadAllBytes((Join-Path $PSScriptRoot $relativePath))
    $nonAscii = $false
    foreach ($value in $bytes) {
        if ($value -gt 127) { $nonAscii = $true; break }
    }
    $hasUtf8Bom = $bytes.Length -ge 3 -and $bytes[0] -eq 239 -and $bytes[1] -eq 187 -and $bytes[2] -eq 191
    if ($nonAscii -and -not $hasUtf8Bom) {
        throw "Non-ASCII PowerShell source requires UTF-8 BOM for Windows PowerShell 5.1: $relativePath"
    }
}
$tokens = $null
$errors = $null
$ast = [System.Management.Automation.Language.Parser]::ParseFile(
    (Join-Path $PSScriptRoot '../tools/Start-StoryAcceptance.ps1'), [ref]$tokens, [ref]$errors)
if ($errors.Count -ne 0) { throw 'Launcher parse failed.' }
foreach ($definition in $ast.FindAll({ param($node)
    $node -is [System.Management.Automation.Language.FunctionDefinitionAst]
}, $false)) {
    if ($definition.Name -in @('Adb-Checked', 'Restore-Connection')) {
        . ([scriptblock]::Create($definition.Extent.Text))
    }
}

$script:calls = [System.Collections.Generic.List[object]]::new()
$script:hashReply = ''
function Invoke-AdbProcessChecked {
    param([string]$AdbPath, [string[]]$Arguments)
    $script:calls.Add($Arguments)
    if (($Arguments -join ' ') -match 'sha256sum') { return $script:hashReply }
    if (($Arguments -join ' ') -match 'reverse --list') { return 'serial tcp:18080 tcp:5080' }
    return 'stub'
}
$Adb = 'stub-never-executed'
$DeviceSerial = '127.0.0.1:16384'
$deviceConfig = '/sdcard/Android/data/com.netmarble.mherosgb/files/server_info.txt'
Adb-Checked -Arguments @('shell', 'echo', 'test') | Out-Null
if (($script:calls[0] -join '|') -ne '-s|127.0.0.1:16384|shell|echo|test') {
    throw 'ADB argument array was truncated or changed.'
}
$script:calls.Clear()
$testDirectory = Join-Path ([System.IO.Path]::GetTempPath()) ('mff-launcher-' + [guid]::NewGuid().ToString('N'))
[System.IO.Directory]::CreateDirectory($testDirectory) | Out-Null
$statePath = Join-Path $testDirectory 'state.json'
$ownedHash = 'A' * 64
try {
    @{serial=$DeviceSerial;sha256=$ownedHash} | ConvertTo-Json | Set-Content -LiteralPath $statePath
    $script:hashReply = ('B' * 64) + ' ' + $deviceConfig
    $rejected = $false
    try { Restore-Connection } catch { $rejected = $true }
    if (-not $rejected -or -not (Test-Path -LiteralPath $statePath)) { throw 'Foreign configuration was not preserved.' }
    if (@($script:calls | Where-Object { ($_ -join ' ') -match 'force-stop|shell rm|reverse --remove' }).Count -ne 0) {
        throw 'Foreign configuration triggered a device mutation.'
    }
    $script:calls.Clear()
    $script:hashReply = $ownedHash + ' ' + $deviceConfig
    Restore-Connection
    if (Test-Path -LiteralPath $statePath) { throw 'Ownership record was not cleared after restoration.' }
    foreach ($expected in @('force-stop', 'shell rm', 'reverse --remove tcp:18080')) {
        if (@($script:calls | Where-Object { ($_ -join ' ') -match [regex]::Escape($expected) }).Count -eq 0) {
            throw "Missing owned restoration step: $expected"
        }
    }
    Write-Host ("PowerShell " + $PSVersionTable.PSVersion + ': 5 offline launcher checks passed: encoding, syntax, argument forwarding, foreign-config preservation, owned restoration.')
}
finally {
    if (Test-Path -LiteralPath $statePath) { Remove-Item -LiteralPath $statePath }
    Remove-Item -LiteralPath $testDirectory
}
