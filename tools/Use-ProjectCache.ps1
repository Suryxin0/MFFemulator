# Dot-source this script to configure only the current PowerShell process and its children.
& {
    $root = Join-Path (Split-Path -Parent $PSScriptRoot) '.local'
    $paths = @{
        TEMP = 'tmp'
        TMP = 'tmp'
        TMPDIR = 'tmp'
        DOTNET_CLI_HOME = 'dotnet'
        NUGET_PACKAGES = 'nuget/packages'
        NUGET_HTTP_CACHE_PATH = 'nuget/http'
        NUGET_PLUGINS_CACHE_PATH = 'nuget/plugins'
        NUGET_SCRATCH = 'nuget/scratch'
        PIP_CACHE_DIR = 'pip'
        PYTHONPYCACHEPREFIX = 'pycache'
        XDG_CACHE_HOME = 'cache'
        MFF_DOWNLOADS = 'downloads'
        WIRESHARK_CONFIG_DIR = 'wireshark'
    }
    foreach ($entry in $paths.GetEnumerator()) {
        $path = Join-Path $root $entry.Value
        [System.IO.Directory]::CreateDirectory($path) | Out-Null
        [Environment]::SetEnvironmentVariable($entry.Key, $path, 'Process')
    }
    $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    $env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
}
