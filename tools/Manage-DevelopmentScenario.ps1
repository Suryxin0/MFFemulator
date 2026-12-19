param(
    [ValidateSet('Create', 'Inspect', 'Restore', 'Run')][string]$Action = 'Create',
    [Parameter(Mandatory = $true)][string]$DataDirectory,
    [switch]$SkipBuild,
    [string]$ToolPath,
    [string]$BundleEachDirectory,
    [ValidateSet('Base', 'HeroClosure', 'Uniform', 'Uru', 'Artifact', 'SpecialEquipment', 'ComicCard', 'AccountProgression', 'MailboxAgent', 'SquadCrafting', 'Shop')][string]$Scenario = 'Base'
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if ($Action -ne 'Create' -and $Scenario -ne 'Base') {
    throw 'Scenario selection is only used with -Action Create.'
}
$root = Split-Path -Parent $PSScriptRoot
. (Join-Path $PSScriptRoot 'Use-ProjectCache.ps1')
function Resolve-FileSystemPath([string]$Path) {
    # PowerShell's location can differ from the process working directory.
    # Unlike Resolve-Path, this also accepts new directories for Create.
    $provider = $null
    $drive = $null
    $resolved = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Path, [ref]$provider, [ref]$drive)
    if ($provider.Name -ne 'FileSystem') { throw 'A filesystem path is required.' }
    return $resolved
}
$DataDirectory = Resolve-FileSystemPath $DataDirectory
if (-not $ToolPath) {
    $ToolPath = Join-Path $root 'tools/MFFemulator.DevTools/bin/Release/net10.0/MFFemulator.DevTools.dll'
}
if (-not $SkipBuild) {
    & dotnet build (Join-Path $root 'MFFemulator.slnx') -c Release --no-restore
    if ($LASTEXITCODE -ne 0) { throw 'Development tools build failed.' }
}
if (-not (Test-Path -LiteralPath $ToolPath)) { throw 'Build the development tool before using -SkipBuild.' }

function Invoke-DevelopmentTool([string[]]$ToolArguments) {
    & dotnet $ToolPath @ToolArguments
    if ($LASTEXITCODE -ne 0) { throw 'Development command failed; existing saves were not replaced without a backup.' }
}

switch ($Action) {
    'Create' {
        $commands = @{
            Base = 'create'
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
        Invoke-DevelopmentTool -ToolArguments @($commands[$Scenario], $DataDirectory, (Join-Path $root 'content/12.4.1'))
    }
    'Inspect' { Invoke-DevelopmentTool -ToolArguments @('inspect', $DataDirectory) }
    'Restore' { Invoke-DevelopmentTool -ToolArguments @('restore', $DataDirectory) }
    'Run' {
        Invoke-DevelopmentTool -ToolArguments @('inspect', $DataDirectory)
        $listeners = [System.Net.NetworkInformation.IPGlobalProperties]::GetIPGlobalProperties().GetActiveTcpListeners()
        if (@($listeners | Where-Object { $_.Port -eq 5080 }).Count -gt 0) {
            throw 'Port 5080 is already used. Stop the existing server yourself before starting this isolated test server.'
        }
        $serverDirectory = Join-Path $root 'src/MFFemulator.Server'
        $server = Join-Path $serverDirectory 'bin/Release/net10.0/MFFemulator.Server.dll'
        if (-not (Test-Path -LiteralPath $server)) { throw 'Build the server first.' }
        if (-not $BundleEachDirectory) {
            $BundleEachDirectory = Join-Path $root 'research/private/12.4.1/bundle-each'
        }
        $BundleEachDirectory = Resolve-FileSystemPath $BundleEachDirectory
        $bundleArguments = @()
        $bundleManifest = Join-Path $BundleEachDirectory 'manifest.json'
        if (Test-Path -LiteralPath $bundleManifest) {
            $bundleArguments = @('--MFF:BundleEachDirectory', $BundleEachDirectory, '--MFF:BundleEachManifest', $bundleManifest)
        }
        Write-Host ('TEST ONLY server: ' + $DataDirectory)
        Write-Host 'Synthetic prerequisites are not natural gameplay completion. No device/network settings are changed.'
        & dotnet $server --contentRoot $serverDirectory --MFF:DataDirectory $DataDirectory --urls http://127.0.0.1:5080 @bundleArguments
        if ($LASTEXITCODE -ne 0) { throw 'Isolated server exited with an error.' }
    }
}
