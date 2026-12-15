Set-StrictMode -Version Latest

function Invoke-AdbProcessChecked {
    param(
        [Parameter(Mandatory = $true)][string]$AdbPath,
        [Parameter(Mandatory = $true)][string[]]$Arguments
    )

    $previousPreference = $ErrorActionPreference
    $output = @()
    $exitCode = 0
    try {
        # adb writes normal lifecycle messages (including daemon startup) to stderr.
        # Windows PowerShell must therefore inspect the native exit code instead of
        # promoting every stderr line to a terminating NativeCommandError.
        $ErrorActionPreference = "Continue"
        $output = @(& $AdbPath @Arguments 2>&1)
        $exitCode = $LASTEXITCODE
    }
    finally {
        $ErrorActionPreference = $previousPreference
    }
    if ($exitCode -ne 0) {
        throw "ADB command failed ($($Arguments -join ' ')): $($output -join [Environment]::NewLine)"
    }
    return $output
}

function Invoke-AdbProcessQuiet {
    param(
        [Parameter(Mandatory = $true)][string]$AdbPath,
        [Parameter(Mandatory = $true)][string[]]$Arguments
    )

    $previousPreference = $ErrorActionPreference
    try {
        $ErrorActionPreference = "Continue"
        & $AdbPath @Arguments 2>&1 | Out-Null
        return $LASTEXITCODE -eq 0
    }
    finally {
        $ErrorActionPreference = $previousPreference
    }
}

function Test-MumuTcpAdbSerial {
    param([Parameter(Mandatory = $true)][string]$DeviceSerial)

    return $DeviceSerial -match '^[^:\s]+:\d+$'
}

function Test-AdbDeviceOnline {
    param(
        [Parameter(Mandatory = $true)][AllowEmptyString()][string[]]$DeviceLines,
        [Parameter(Mandatory = $true)][string]$DeviceSerial
    )

    foreach ($line in $DeviceLines) {
        $match = [regex]::Match([string]$line, '^\s*(\S+)\s+device(?:\s|$)')
        if ($match.Success -and $match.Groups[1].Value -eq $DeviceSerial) { return $true }
    }
    return $false
}

function Connect-MumuAdbTarget {
    param(
        [Parameter(Mandatory = $true)][string]$AdbPath,
        [Parameter(Mandatory = $true)][string]$DeviceSerial
    )

    if (-not (Test-MumuTcpAdbSerial -DeviceSerial $DeviceSerial)) { return $false }
    return Invoke-AdbProcessQuiet -AdbPath $AdbPath -Arguments @("connect", $DeviceSerial)
}

function Select-MumuAdbSerial {
    param(
        [Parameter(Mandatory = $true)][AllowEmptyString()][string[]]$DeviceLines,
        [string]$DeviceSerial = "",
        [string]$PreferredSerial = "127.0.0.1:16384"
    )

    $candidates = @(
        foreach ($line in $DeviceLines) {
            $match = [regex]::Match([string]$line, '^\s*(\S+)\s+device(?:\s|$)')
            if ($match.Success) { $match.Groups[1].Value }
        }
    )
    $online = @($candidates | Sort-Object -Unique)

    if (-not [string]::IsNullOrWhiteSpace($DeviceSerial)) {
        if ($DeviceSerial -match '\s') {
            throw "ADB device serial cannot contain whitespace: $DeviceSerial"
        }
        if ($online -notcontains $DeviceSerial) {
            $available = if ($online.Count -eq 0) { "none" } else { $online -join ', ' }
            throw "ADB target '$DeviceSerial' is not online. Online devices: $available"
        }
        return $DeviceSerial
    }

    if ($online -contains $PreferredSerial) { return $PreferredSerial }
    if ($online.Count -eq 1) { return $online[0] }
    if ($online.Count -eq 0) {
        throw "No online ADB device was found. Start MuMu or pass -DeviceSerial for another instance."
    }

    throw "Multiple online ADB devices were found and MuMu '$PreferredSerial' is not among them. Pass -DeviceSerial explicitly. Online devices: $($online -join ', ')"
}

function Resolve-MumuAdbSerial {
    param(
        [Parameter(Mandatory = $true)][string]$AdbPath,
        [string]$DeviceSerial = "",
        [string]$PreferredSerial = "127.0.0.1:16384"
    )

    Invoke-AdbProcessChecked -AdbPath $AdbPath -Arguments @("start-server") | Out-Null
    $deviceLines = @(Invoke-AdbProcessChecked -AdbPath $AdbPath -Arguments @("devices", "-l"))
    $connectTarget = if ([string]::IsNullOrWhiteSpace($DeviceSerial)) { $PreferredSerial } else { $DeviceSerial }
    if (-not (Test-AdbDeviceOnline -DeviceLines $deviceLines -DeviceSerial $connectTarget) -and
        (Test-MumuTcpAdbSerial -DeviceSerial $connectTarget)) {
        Connect-MumuAdbTarget -AdbPath $AdbPath -DeviceSerial $connectTarget | Out-Null
        $deviceLines = @(Invoke-AdbProcessChecked -AdbPath $AdbPath -Arguments @("devices", "-l"))
    }
    return Select-MumuAdbSerial -DeviceLines $deviceLines -DeviceSerial $DeviceSerial -PreferredSerial $PreferredSerial
}

function Wait-MumuAdbRoot {
    param(
        [Parameter(Mandatory = $true)][string]$AdbPath,
        [Parameter(Mandatory = $true)][string]$DeviceSerial,
        [int]$TimeoutSeconds = 30
    )

    Invoke-AdbProcessChecked -AdbPath $AdbPath -Arguments @("start-server") | Out-Null
    $state = ""
    $deadline = [DateTime]::UtcNow.AddSeconds($TimeoutSeconds)
    while ([DateTime]::UtcNow -lt $deadline) {
        if (Test-MumuTcpAdbSerial -DeviceSerial $DeviceSerial) {
            Connect-MumuAdbTarget -AdbPath $AdbPath -DeviceSerial $DeviceSerial | Out-Null
        }
        $state = (& $AdbPath -s $DeviceSerial get-state 2>$null | Out-String).Trim()
        if ($LASTEXITCODE -eq 0 -and $state -eq "device") { break }
        Start-Sleep -Milliseconds 500
    }
    if ($state -ne "device") {
        throw "ADB target '$DeviceSerial' did not become available within $TimeoutSeconds seconds."
    }

    Invoke-AdbProcessChecked -AdbPath $AdbPath -Arguments @("-s", $DeviceSerial, "root") | Out-Null
    $deadline = [DateTime]::UtcNow.AddSeconds($TimeoutSeconds)
    while ([DateTime]::UtcNow -lt $deadline) {
        if (Test-MumuTcpAdbSerial -DeviceSerial $DeviceSerial) {
            Connect-MumuAdbTarget -AdbPath $AdbPath -DeviceSerial $DeviceSerial | Out-Null
        }
        $identity = (& $AdbPath -s $DeviceSerial shell id 2>$null | Out-String).Trim()
        if ($LASTEXITCODE -eq 0 -and $identity -match '^uid=0\(root\)') { return }
        Start-Sleep -Milliseconds 500
    }
    throw "ADB target '$DeviceSerial' did not become root within $TimeoutSeconds seconds."
}

function Invoke-AdbChecked {
    param(
        [Parameter(Mandatory = $true)][string]$AdbPath,
        [Parameter(Mandatory = $true)][string]$DeviceSerial,
        [Parameter(Mandatory = $true)][string[]]$Arguments
    )

    return Invoke-AdbProcessChecked `
        -AdbPath $AdbPath `
        -Arguments (@("-s", $DeviceSerial) + $Arguments)
}

function Test-AdbCommand {
    param(
        [Parameter(Mandatory = $true)][string]$AdbPath,
        [Parameter(Mandatory = $true)][string]$DeviceSerial,
        [Parameter(Mandatory = $true)][string[]]$Arguments
    )

    $previousPreference = $ErrorActionPreference
    try {
        $ErrorActionPreference = "Continue"
        & $AdbPath -s $DeviceSerial @Arguments 2>$null | Out-Null
        return $LASTEXITCODE -eq 0
    }
    finally {
        $ErrorActionPreference = $previousPreference
    }
}
