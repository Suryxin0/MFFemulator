# Offline regression only: dotnet is a stub, no database or server is touched.
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '../tools/Use-ProjectCache.ps1')
$scriptPath = Join-Path $PSScriptRoot '../tools/Manage-DevelopmentScenario.ps1'
$errors = $null; $tokens = $null
$ast = [System.Management.Automation.Language.Parser]::ParseFile($scriptPath, [ref]$tokens, [ref]$errors)
if ($errors.Count -gt 0) { throw 'Development launcher syntax failed.' }
$launch = @($ast.FindAll({ param($node)
    $node -is [System.Management.Automation.Language.CommandAst] -and
    $node.Extent.Text -match '--MFF:DataDirectory'
}, $true))
if ($launch.Count -ne 1 -or $launch[0].Extent.Text -notmatch '--contentRoot\s+\$serverDirectory') {
    throw 'Run must explicitly forward the server content root from any working directory.'
}
if ($launch[0].Extent.Text -notmatch '@bundleArguments' -or
    $ast.Extent.Text -notmatch "'--MFF:BundleEachDirectory'" -or
    $ast.Extent.Text -notmatch "'--MFF:BundleEachManifest'") {
    throw 'Run must forward the prepared resource directory and manifest together.'
}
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
    $createCommands = @{
        HeroClosure = 'create-hero-closure'
        Uniform = 'create-uniform'
        Uru = 'create-uru'
        Artifact = 'create-artifact'
        SpecialEquipment = 'create-special-equipment'
        ComicCard = 'create-comic-card'
        AccountProgression = 'create-account-progression'
        MailboxAgent = 'create-mailbox-agent'
        SquadCrafting = 'create-squad-crafting'
        Shop = 'create-shop'
    }
    foreach ($entry in $createCommands.GetEnumerator()) {
        & $scriptPath -Action Create -Scenario $entry.Key -DataDirectory $target -ToolPath $fake -SkipBuild
        $call = $global:MffDevCalls[$global:MffDevCalls.Count - 1]
        if ($call[0] -ne $fake -or $call[1] -ne $entry.Value -or $call[2] -ne $target) {
            throw "Scenario forwarding failed for $($entry.Key)."
        }
    }
    $countBeforeIgnoredScenario = $global:MffDevCalls.Count
    $rejectedScenario = $false
    try { & $scriptPath -Action Inspect -Scenario ComicCard -DataDirectory $target -ToolPath $fake -SkipBuild }
    catch { $rejectedScenario = $_.Exception.Message -like '*only used with -Action Create*' }
    if (-not $rejectedScenario -or $global:MffDevCalls.Count -ne $countBeforeIgnoredScenario) {
        throw 'Scenario selection must not affect an existing test directory.'
    }
    $processDirectory = [Environment]::CurrentDirectory
    $location = Join-Path $PSScriptRoot '..'
    Push-Location -LiteralPath $location
    try {
        [Environment]::CurrentDirectory = [System.IO.Path]::GetTempPath()
        $relative = './runtime/development/new target with spaces'
        $expected = [System.IO.Path]::Combine((Get-Location).ProviderPath, 'runtime', 'development', 'new target with spaces')
        foreach ($action in @('Create', 'Inspect')) {
            & $scriptPath -Action $action -DataDirectory $relative -ToolPath $fake -SkipBuild
            $call = $global:MffDevCalls[$global:MffDevCalls.Count - 1]
            if ($call[1] -ne $action.ToLowerInvariant() -or $call[2] -ne $expected) {
                throw "Relative path must resolve from the PowerShell location, not the process working directory: $($call[2])"
            }
        }
    }
    finally {
        Pop-Location
        [Environment]::CurrentDirectory = $processDirectory
    }
    $global:MffDevExit = 1; $failed = $false
    try { & $scriptPath -Action Inspect -DataDirectory $target -ToolPath $fake -SkipBuild } catch { $failed = $true }
    if (-not $failed) { throw 'Native failure was swallowed.' }
    $global:MffDevExit = 0
    & $scriptPath -Action Inspect -DataDirectory $target -ToolPath $fake
    if (@($global:MffDevCalls | Where-Object { $_[0] -eq 'build' }).Count -ne 1) { throw 'Build forwarding failed.' }
    Write-Host ('PowerShell ' + $PSVersionTable.PSVersion + ': 19 offline development-tool checks passed.')
}
finally { Remove-Item -LiteralPath $fake }
