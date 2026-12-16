# Offline regression only: dotnet is a stub, no database or server is touched.
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '../tools/Use-ProjectCache.ps1')
$scriptPath = Join-Path $PSScriptRoot '../tools/Manage-DevelopmentScenario.ps1'
$errors = $null; $tokens = $null
$null = [System.Management.Automation.Language.Parser]::ParseFile($scriptPath, [ref]$tokens, [ref]$errors)
if ($errors.Count -gt 0) { throw 'Development launcher syntax failed.' }
$global:MffDevCalls = New-Object 'System.Collections.Generic.List[object]'
$global:MffDevExit = 0
function dotnet {
    $global:MffDevCalls.Add(@($args))
    $global:LASTEXITCODE = $global:MffDevExit
}
$fake = Join-Path ([System.IO.Path]::GetTempPath()) ('dev-tool-' + [guid]::NewGuid().ToString('N') + '.dll')
$target = Join-Path ([System.IO.Path]::GetTempPath()) 'development target with spaces'
[System.IO.File]::WriteAllText($fake, '')
try {
    foreach ($action in @('Create', 'Inspect', 'Restore')) {
        & $scriptPath -Action $action -DataDirectory $target -ToolPath $fake -SkipBuild
        $call = $global:MffDevCalls[$global:MffDevCalls.Count - 1]
        if ($call[0] -ne $fake -or $call[1] -ne $action.ToLowerInvariant() -or $call[2] -ne $target) {
            throw 'Argument forwarding changed a path or action.'
        }
    }
    $global:MffDevExit = 1; $failed = $false
    try { & $scriptPath -Action Inspect -DataDirectory $target -ToolPath $fake -SkipBuild } catch { $failed = $true }
    if (-not $failed) { throw 'Native failure was swallowed.' }
    $global:MffDevExit = 0
    & $scriptPath -Action Inspect -DataDirectory $target -ToolPath $fake
    if (@($global:MffDevCalls | Where-Object { $_[0] -eq 'build' }).Count -ne 1) { throw 'Build forwarding failed.' }
    Write-Host ('PowerShell ' + $PSVersionTable.PSVersion + ': 6 offline development-tool checks passed.')
}
finally { Remove-Item -LiteralPath $fake }
