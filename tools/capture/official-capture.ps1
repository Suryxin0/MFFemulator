param(
    [ValidateSet("help", "preflight", "start", "ready", "status", "stop", "abort")]
    [string]$Action = "help",
    [string]$Label = "",
    [string]$Adb = "F:\Software\MuMuPlayer\nx_main\adb.exe",
    [string]$DeviceSerial = "",
    [string]$GameIp = "",
    [string]$GameHost = "gs-mherosgb-game.netmarble.com",
    [int]$ProxyPort = 18081,
    [string]$Python = "",
    [string]$CaptureToolRoot = $PSScriptRoot,
    [string]$MitmPython = "",
    [string]$Mitmdump = "",
    [string]$MitmConfDir = "",
    [switch]$NoLaunch,
    [switch]$SkipDecode
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"
. (Join-Path $PSScriptRoot "_mumu-common.ps1")

$script:Package = "com.netmarble.mherosgb"
$script:WorkspaceRoot = (Resolve-Path (Join-Path $PSScriptRoot "../..")).Path
. (Join-Path $script:WorkspaceRoot "tools/Use-ProjectCache.ps1")
$script:ActiveStatePath = Join-Path $script:WorkspaceRoot "runtime/capture-active.json"
$script:PrivateRoot = Join-Path $script:WorkspaceRoot "research/private/capture/sessions"
$script:CaptureRoot = Join-Path $script:WorkspaceRoot "research/private/capture/pcap"
$script:SessionRoot = Join-Path $script:WorkspaceRoot "research/private/capture/manifests"
$script:SummaryRoot = Join-Path $script:WorkspaceRoot "research/private/capture/summaries"
$script:Observer = Join-Path $PSScriptRoot "official_capture_bootstrap_observer.py"
$script:HashHelper = Join-Path $PSScriptRoot "official_capture_cert_hash.py"
if (-not $Python) { $Python = Join-Path $script:WorkspaceRoot ".local/capture-venv/Scripts/python.exe" }
if (-not $MitmPython) { $MitmPython = $Python }
if (-not $Mitmdump) { $Mitmdump = Join-Path (Split-Path -Parent $MitmPython) "mitmdump.exe" }
if (-not $MitmConfDir) { $MitmConfDir = Join-Path $script:WorkspaceRoot "research/private/capture/ca" }

function Show-CaptureHelp {
    Write-Host "MFFemulator official capture workflow"
    Write-Host "  preflight  Read-only conflict/tool/device check"
    Write-Host "  start      Create a capture session and launch a fresh official login"
    Write-Host "  ready      After reaching the lobby, verify the key and restore pure official routing"
    Write-Host "  status     Show safe session readiness (never prints keys or payloads)"
    Write-Host "  stop       Stop tcpdump, pull/hash/decode, clean up, and archive the session"
    Write-Host "  abort      Clean only this session's resources and archive it without decoding"
    Write-Host ""
    Write-Host "Start requires a short ASCII label, for example: comic_card_probability_10245"
}

function Write-CaptureState {
    param([Parameter(Mandatory = $true)]$State)
    [System.IO.Directory]::CreateDirectory((Split-Path -Parent $script:ActiveStatePath)) | Out-Null
    $State.updated_at = [DateTimeOffset]::UtcNow.ToUnixTimeSeconds()
    $json = $State | ConvertTo-Json -Depth 8
    [System.IO.File]::WriteAllText(
        $script:ActiveStatePath,
        $json + [Environment]::NewLine,
        [System.Text.UTF8Encoding]::new($false)
    )
}

function Read-CaptureState {
    if (-not (Test-Path -LiteralPath $script:ActiveStatePath)) {
        throw "No active official-capture session exists. Run -Action start first."
    }
    return Get-Content -Raw -LiteralPath $script:ActiveStatePath | ConvertFrom-Json
}

function Get-StateValue {
    param($State, [string]$Name, $Default = $null)
    $property = $State.PSObject.Properties[$Name]
    if ($null -eq $property -or $null -eq $property.Value) { return $Default }
    return $property.Value
}

function Invoke-AdbProbe {
    param(
        [Parameter(Mandatory = $true)][string]$AdbPath,
        [Parameter(Mandatory = $true)][string]$Serial,
        [Parameter(Mandatory = $true)][string[]]$Arguments
    )
    $previousPreference = $ErrorActionPreference
    try {
        $ErrorActionPreference = "Continue"
        $output = @(& $AdbPath -s $Serial @Arguments 2>&1)
        $code = $LASTEXITCODE
    }
    finally {
        $ErrorActionPreference = $previousPreference
    }
    return [pscustomobject]@{ Code = $code; Text = ($output | Out-String).Trim() }
}

function Invoke-DeviceShellChecked {
    param(
        [Parameter(Mandatory = $true)][string]$AdbPath,
        [Parameter(Mandatory = $true)][string]$DeviceSerial,
        [Parameter(Mandatory = $true)][string]$Command
    )
    if ([string]::IsNullOrWhiteSpace($Command) -or $Command.IndexOf([char]0) -ge 0) {
        throw "Refusing to execute an empty or invalid device shell command."
    }
    return Invoke-AdbChecked -AdbPath $AdbPath -DeviceSerial $DeviceSerial -Arguments @("shell", $Command)
}

function Wait-CaptureStateAdbRoot {
    param([Parameter(Mandatory = $true)]$State)
    Wait-MumuAdbRoot -AdbPath ([string]$State.adb) -DeviceSerial ([string]$State.device_serial)
}

function Resolve-OfficialGameIps {
    param(
        [string]$AdbPath,
        [string]$Serial,
        [string]$HostName,
        [string]$ExplicitIps
    )
    $raw = @(
        $ExplicitIps -split '[,;\s]+' |
            Where-Object { -not [string]::IsNullOrWhiteSpace($_) }
    )
    if ($raw.Count -eq 0) {
        $getent = Invoke-AdbProbe -AdbPath $AdbPath -Serial $Serial -Arguments @(
            "shell", "getent", "ahostsv4", $HostName
        )
        if ($getent.Code -eq 0) {
            $raw = @([regex]::Matches($getent.Text, '(?<![0-9.])(?:[0-9]{1,3}\.){3}[0-9]{1,3}(?![0-9.])') |
                ForEach-Object { $_.Value })
        }
        if ($raw.Count -eq 0) {
            $ping = Invoke-AdbProbe -AdbPath $AdbPath -Serial $Serial -Arguments @(
                "shell", "ping", "-c", "1", "-W", "2", $HostName
            )
            $raw = @([regex]::Matches($ping.Text, '(?<![0-9.])(?:[0-9]{1,3}\.){3}[0-9]{1,3}(?![0-9.])') |
                ForEach-Object { $_.Value })
        }
    }
    $valid = @()
    foreach ($candidate in ($raw | Select-Object -Unique)) {
        $parsed = $null
        if (
            [System.Net.IPAddress]::TryParse($candidate, [ref]$parsed) -and
            $parsed.AddressFamily -eq [System.Net.Sockets.AddressFamily]::InterNetwork -and
            -not [System.Net.IPAddress]::IsLoopback($parsed)
        ) {
            $valid += $candidate
        }
    }
    if ($valid.Count -eq 0) {
        throw "The device did not resolve a usable IPv4 for $HostName. Enable VPN TUN or pass -GameIp explicitly."
    }
    if ($valid.Count -gt 8) {
        throw "The device resolved too many target IPv4 addresses. Pass the currently observed game -GameIp explicitly."
    }
    return @($valid)
}

function Get-CaptureEnvironment {
    param([string]$AdbPath, [string]$Serial)
    $reverse = Invoke-AdbProbe -AdbPath $AdbPath -Serial $Serial -Arguments @("reverse", "--list")
    $nat = Invoke-AdbProbe -AdbPath $AdbPath -Serial $Serial -Arguments @(
        "shell", "iptables", "-t", "nat", "-S", "OUTPUT"
    )
    $mount = Invoke-AdbProbe -AdbPath $AdbPath -Serial $Serial -Arguments @("shell", "mount")
    $tcpdump = Invoke-AdbProbe -AdbPath $AdbPath -Serial $Serial -Arguments @("shell", "pidof", "tcpdump")
    $listener = @(Get-NetTCPConnection -State Listen -LocalPort $ProxyPort -ErrorAction SilentlyContinue)
    return [pscustomobject]@{
        Reverse = $reverse.Text
        Nat = $nat.Text
        Mount = $mount.Text
        Tcpdump = $tcpdump.Text
        ProxyListenerCount = $listener.Count
    }
}

function Assert-CleanCaptureEnvironment {
    param($Environment)
    $problems = @()
    if ($Environment.ProxyListenerCount -ne 0) { $problems += "host port $ProxyPort is already listening" }
    if ($Environment.Tcpdump) { $problems += "a device tcpdump process already exists" }
    if ($Environment.Reverse -match 'tcp:(18080|18081|18443)') { $problems += "an OpenMFF/capture ADB reverse already exists" }
    if ($Environment.Nat -match '--to-ports (18080|18081|18443)') { $problems += "an OpenMFF/capture NAT redirect already exists" }
    if ($Environment.Mount -match '/apex/com\.android\.conscrypt/cacerts') { $problems += "the Conscrypt CA directory is already a bind mount" }
    if ($Environment.Mount -match '/system/etc/hosts') { $problems += "a hosts overlay is still mounted" }
    if ($problems.Count -ne 0) {
        throw "Capture preflight refused to continue: $($problems -join '; '). Clean the known route first; the capture tool will not remove unknown resources."
    }
}

function Assert-CaptureTools {
    foreach ($path in @($Adb, $Python, $MitmPython, $Mitmdump, $script:Observer, $script:HashHelper)) {
        if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { throw "Required capture tool is missing: $path" }
    }
    foreach ($path in @(
        (Join-Path $CaptureToolRoot "decode_mff_protocol.py"),
        (Join-Path $CaptureToolRoot "requirements.txt")
    )) {
        if (-not (Test-Path -LiteralPath $path)) { throw "Required decoder asset is missing: $path" }
    }
    $ca = Join-Path $MitmConfDir "mitmproxy-ca-cert.pem"
    if (-not (Test-Path -LiteralPath $ca -PathType Leaf)) { throw "mitmproxy public CA certificate is missing: $ca" }
    return $ca
}

function Get-PackageUid {
    param([string]$AdbPath, [string]$Serial)
    $result = Invoke-AdbChecked -AdbPath $AdbPath -DeviceSerial $Serial -Arguments @(
        "shell", "pm", "list", "packages", "-U", $script:Package
    ) | Out-String
    $match = [regex]::Match($result, 'uid:(\d+)')
    if (-not $match.Success) { throw "Could not read the Android UID for $script:Package." }
    return [int]$match.Groups[1].Value
}

function Stop-OwnedProxy {
    param($State)
    $listenerPid = [int](Get-StateValue $State "proxy_pid" 0)
    $launcherPid = [int](Get-StateValue $State "proxy_launcher_pid" 0)
    foreach ($proxyPid in @($listenerPid, $launcherPid) | Where-Object { $_ -gt 0 } | Select-Object -Unique) {
        $process = Get-Process -Id $proxyPid -ErrorAction SilentlyContinue
        if ($null -eq $process) { continue }
        $record = Get-CimInstance Win32_Process -Filter "ProcessId=$proxyPid" -ErrorAction SilentlyContinue
        $commandLine = if ($null -eq $record) { "" } else { [string]$record.CommandLine }
        $actual = ""
        try { $actual = [string]$process.Path } catch { $actual = "" }
        $expectedLauncher = [string](Get-StateValue $State "mitmdump" "")
        $isLauncher = $false
        if ($actual -and $expectedLauncher) {
            try {
                $isLauncher = (Resolve-Path -LiteralPath $actual).Path -eq (Resolve-Path -LiteralPath $expectedLauncher).Path
            }
            catch { $isLauncher = $false }
        }
        $isOwnedChild = (
            $commandLine -match [regex]::Escape([string]$script:Observer) -and
            $commandLine -match [regex]::Escape([string]$State.private_dir) -and
            $commandLine -match "--listen-port\s+$([regex]::Escape([string]$State.proxy_port))(\s|$)" -and
            $commandLine -match [regex]::Escape($expectedLauncher)
        )
        if (-not $isLauncher -and -not $isOwnedChild) {
            if ($null -eq (Get-Process -Id $proxyPid -ErrorAction SilentlyContinue)) { continue }
            throw "Refusing to stop PID $proxyPid because its executable/command line does not identify this capture session."
        }
        Stop-Process -Id $proxyPid -Force
        $process.WaitForExit(5000) | Out-Null
    }
}

function Remove-BootstrapRouting {
    param($State)
    $serial = [string]$State.device_serial
    $adbPath = [string]$State.adb
    $uid = [string]$State.package_uid
    foreach ($ip in @($State.game_ips)) {
        while (Test-AdbCommand -AdbPath $adbPath -DeviceSerial $serial -Arguments @(
            "shell", "iptables", "-t", "nat", "-C", "OUTPUT", "-p", "tcp", "-d", [string]$ip,
            "--dport", "443", "-m", "owner", "--uid-owner", $uid, "-j", "REDIRECT", "--to-ports", [string]$State.proxy_port
        )) {
            Invoke-AdbChecked -AdbPath $adbPath -DeviceSerial $serial -Arguments @(
                "shell", "iptables", "-t", "nat", "-D", "OUTPUT", "-p", "tcp", "-d", [string]$ip,
                "--dport", "443", "-m", "owner", "--uid-owner", $uid, "-j", "REDIRECT", "--to-ports", [string]$State.proxy_port
            ) | Out-Null
        }
    }
    Test-AdbCommand -AdbPath $adbPath -DeviceSerial $serial -Arguments @(
        "reverse", "--remove", "tcp:$($State.proxy_port)"
    ) | Out-Null

    $overlay = [string]$State.ca_overlay
    if ($overlay -notmatch '^/data/local/tmp/openmff-official-[a-z0-9_-]+-cacerts$') {
        throw "Refusing to clean an unverified CA overlay path: $overlay"
    }
    $mount = Invoke-AdbProbe -AdbPath $adbPath -Serial $serial -Arguments @("shell", "mount")
    $mountInfo = Invoke-AdbProbe -AdbPath $adbPath -Serial $serial -Arguments @("shell", "cat", "/proc/self/mountinfo")
    $overlayShort = $overlay -replace '^/data', ''
    $targetPattern = '/apex/com\.android\.conscrypt/cacerts'
    $ourMount = ($mountInfo.Text -match [regex]::Escape($overlay)) -or ($mountInfo.Text -match [regex]::Escape($overlayShort))
    $targetMounted = ($mount.Text -match $targetPattern) -or ($mountInfo.Text -match $targetPattern)
    if ($targetMounted) {
        if (-not $ourMount) { throw "Refusing to unmount a Conscrypt CA overlay not owned by this capture session." }
        Invoke-AdbChecked -AdbPath $adbPath -DeviceSerial $serial -Arguments @(
            "shell", "umount", "/apex/com.android.conscrypt/cacerts"
        ) | Out-Null
    }
    Invoke-AdbChecked -AdbPath $adbPath -DeviceSerial $serial -Arguments @(
        "shell", "rm", "-rf", $overlay
    ) | Out-Null
    Stop-OwnedProxy -State $State
}

function Get-OwnedTcpdumpRunning {
    param($State)
    $pidValue = [int](Get-StateValue $State "tcpdump_pid" 0)
    if ($pidValue -le 0) { return $false }
    $probe = Invoke-AdbProbe -AdbPath ([string]$State.adb) -Serial ([string]$State.device_serial) -Arguments @(
        "shell", "tr '\000' ' ' < /proc/$pidValue/cmdline 2>/dev/null"
    )
    if ($probe.Code -ne 0 -or -not $probe.Text) { return $false }
    if ($probe.Text -notmatch [regex]::Escape([string]$State.device_pcap)) {
        throw "Refusing to signal device PID $pidValue because its command line does not contain this session's PCAP path."
    }
    return $true
}

function Stop-OwnedTcpdump {
    param($State)
    if (-not (Get-OwnedTcpdumpRunning -State $State)) { return }
    $pidValue = [int]$State.tcpdump_pid
    Invoke-AdbChecked -AdbPath ([string]$State.adb) -DeviceSerial ([string]$State.device_serial) -Arguments @(
        "shell", "kill", "-2", [string]$pidValue
    ) | Out-Null
    $deadline = [DateTime]::UtcNow.AddSeconds(15)
    while ([DateTime]::UtcNow -lt $deadline) {
        Start-Sleep -Milliseconds 300
        if (-not (Get-OwnedTcpdumpRunning -State $State)) { return }
    }
    throw "This session's tcpdump did not stop after SIGINT. Its device file was preserved."
}

function Remove-ExactDeviceCaptureFiles {
    param($State)
    foreach ($path in @([string]$State.device_pcap, [string]$State.device_log)) {
        if ($path -notmatch '^/data/local/tmp/openmff-official-[a-z0-9_-]+\.(pcap|log)$') {
            throw "Refusing to remove an unverified device capture path: $path"
        }
        Invoke-AdbChecked -AdbPath ([string]$State.adb) -DeviceSerial ([string]$State.device_serial) -Arguments @(
            "shell", "rm", "-f", $path
        ) | Out-Null
    }
}

function Preserve-DeviceCaptureLog {
    param([Parameter(Mandatory = $true)]$State)
    $deviceLog = [string]$State.device_log
    if ($deviceLog -notmatch '^/data/local/tmp/openmff-official-[a-z0-9_-]+\.log$') {
        throw "Refusing to preserve an unverified device capture log path: $deviceLog"
    }
    $target = Join-Path ([string]$State.private_dir) "start-failure-device.log"
    $pull = Invoke-AdbProbe -AdbPath ([string]$State.adb) -Serial ([string]$State.device_serial) -Arguments @(
        "pull", $deviceLog, $target
    )
    if ($pull.Code -eq 0 -and (Test-Path -LiteralPath $target -PathType Leaf)) { return $target }
    return ""
}

function Write-ArchivedManifest {
    param($State, [string]$Outcome, [string]$PcapSha256 = "", [bool]$Decoded = $false)
    $manifestDir = [string]$State.manifest_dir
    [System.IO.Directory]::CreateDirectory($manifestDir) | Out-Null
    $manifest = [ordered]@{
        schema_version = 1
        session_tag = [string]$State.session_tag
        label = [string]$State.label
        outcome = $Outcome
        created_at = [long]$State.created_at
        completed_at = [DateTimeOffset]::UtcNow.ToUnixTimeSeconds()
        game_host = [string]$State.game_host
        game_ips = @($State.game_ips)
        device_serial = [string]$State.device_serial
        pcap = [string]$State.host_pcap
        pcap_sha256 = $PcapSha256
        decoded = $Decoded
        safe_summary = [string]$State.safe_summary
        private_directory = [string]$State.private_dir
        privacy = "Raw PCAP, packet key, proxy flow and decoded payloads are private. Share only this tag and reviewed summaries."
    }
    $target = Join-Path $manifestDir "manifest.json"
    [System.IO.File]::WriteAllText(
        $target,
        ($manifest | ConvertTo-Json -Depth 6) + [Environment]::NewLine,
        [System.Text.UTF8Encoding]::new($false)
    )
    return $target
}

function Invoke-Preflight {
    $ca = Assert-CaptureTools
    if (Test-Path -LiteralPath $script:ActiveStatePath) {
        throw "An active capture state already exists: $script:ActiveStatePath. Use -Action status, stop, or abort."
    }
    $serial = Resolve-MumuAdbSerial -AdbPath $Adb -DeviceSerial $DeviceSerial
    $identity = Invoke-AdbProbe -AdbPath $Adb -Serial $serial -Arguments @("shell", "id")
    if ($identity.Code -ne 0 -or $identity.Text -notmatch '^uid=0\(root\)') {
        throw "MuMu ADB target $serial is online but not root. Preflight is read-only and will not change that. Run -Action start directly (it requests adb root), or run disconnect-mumu.ps1 after connecting ADB and then retry preflight."
    }
    $environment = Get-CaptureEnvironment -AdbPath $Adb -Serial $serial
    Assert-CleanCaptureEnvironment -Environment $environment
    $ips = Resolve-OfficialGameIps -AdbPath $Adb -Serial $serial -HostName $GameHost -ExplicitIps $GameIp
    Write-Host "Preflight passed."
    Write-Host "  ADB target: $serial"
    Write-Host "  Game host: $GameHost"
    Write-Host "  Device IPv4: $($ips -join ', ')"
    Write-Host "  Proxy port: $ProxyPort (free)"
    Write-Host "  Public CA: $ca"
}

function Start-Capture {
    if ($Label -notmatch '^[A-Za-z0-9][A-Za-z0-9_-]{0,47}$') {
        throw "Start requires -Label with 1-48 ASCII letters, digits, underscores, or hyphens."
    }
    $ca = Assert-CaptureTools
    if (Test-Path -LiteralPath $script:ActiveStatePath) {
        throw "An active capture already exists. Run -Action status, stop, or abort first."
    }
    $serial = Resolve-MumuAdbSerial -AdbPath $Adb -DeviceSerial $DeviceSerial
    Wait-MumuAdbRoot -AdbPath $Adb -DeviceSerial $serial
    $environment = Get-CaptureEnvironment -AdbPath $Adb -Serial $serial
    Assert-CleanCaptureEnvironment -Environment $environment
    $ips = Resolve-OfficialGameIps -AdbPath $Adb -Serial $serial -HostName $GameHost -ExplicitIps $GameIp
    $uid = Get-PackageUid -AdbPath $Adb -Serial $serial
    $tag = (Get-Date -Format "yyyyMMdd_HHmmss") + "_" + $Label.ToLowerInvariant()
    $privateDir = Join-Path $script:PrivateRoot $tag
    $manifestDir = Join-Path $script:SessionRoot $tag
    $hostPcap = Join-Path $script:CaptureRoot ($tag + ".pcap")
    $safeSummary = Join-Path $script:SummaryRoot ($tag + ".json")
    foreach ($directory in @($privateDir, $manifestDir, $script:CaptureRoot, $script:SummaryRoot)) {
        [System.IO.Directory]::CreateDirectory($directory) | Out-Null
    }
    $devicePcap = "/data/local/tmp/openmff-official-$tag.pcap"
    $deviceLog = "/data/local/tmp/openmff-official-$tag.log"
    $overlay = "/data/local/tmp/openmff-official-$tag-cacerts"
    $state = [pscustomobject][ordered]@{
        schema_version = 1
        phase = "preparing"
        label = $Label
        session_tag = $tag
        created_at = [DateTimeOffset]::UtcNow.ToUnixTimeSeconds()
        updated_at = 0
        adb = (Resolve-Path -LiteralPath $Adb).Path
        device_serial = $serial
        package_uid = $uid
        game_host = $GameHost
        game_ips = @($ips)
        proxy_port = $ProxyPort
        mitmdump = (Resolve-Path -LiteralPath $Mitmdump).Path
        private_dir = $privateDir
        manifest_dir = $manifestDir
        host_pcap = $hostPcap
        safe_summary = $safeSummary
        device_pcap = $devicePcap
        device_log = $deviceLog
        ca_overlay = $overlay
        proxy_pid = 0
        proxy_launcher_pid = 0
        tcpdump_pid = 0
        routing_installed = $false
    }
    Write-CaptureState -State $state
    try {
        $hash = (& $MitmPython $script:HashHelper $ca 2>&1 | Out-String).Trim()
        if ($LASTEXITCODE -ne 0 -or $hash -notmatch '^[0-9a-f]{8}$') {
            throw "Could not calculate the Android legacy subject hash for the configured public CA."
        }
        $oldPrivate = $env:MFF_CAPTURE_PRIVATE_DIR
        $oldToolRoot = $env:MFF_CAPTURE_TOOL_ROOT
        try {
            $env:MFF_CAPTURE_PRIVATE_DIR = $privateDir
            $env:MFF_CAPTURE_TOOL_ROOT = (Resolve-Path -LiteralPath $CaptureToolRoot).Path
            $proxy = Start-Process -FilePath $Mitmdump -ArgumentList @(
                "--mode", "reverse:https://$GameHost", "--listen-host", "127.0.0.1",
                "--listen-port", [string]$ProxyPort, "--set", "confdir=$MitmConfDir",
                "--set", "ssl_insecure=false", "-s", $script:Observer,
                "-w", (Join-Path $privateDir "prelogin.mitm")
            ) -PassThru -WindowStyle Hidden -RedirectStandardOutput (Join-Path $privateDir "proxy.stdout.log") -RedirectStandardError (Join-Path $privateDir "proxy.stderr.log")
        }
        finally {
            if ($null -eq $oldPrivate) { Remove-Item Env:MFF_CAPTURE_PRIVATE_DIR -ErrorAction SilentlyContinue } else { $env:MFF_CAPTURE_PRIVATE_DIR = $oldPrivate }
            if ($null -eq $oldToolRoot) { Remove-Item Env:MFF_CAPTURE_TOOL_ROOT -ErrorAction SilentlyContinue } else { $env:MFF_CAPTURE_TOOL_ROOT = $oldToolRoot }
        }
        $state.proxy_pid = $proxy.Id
        $state.proxy_launcher_pid = $proxy.Id
        Write-CaptureState -State $state
        $deadline = [DateTime]::UtcNow.AddSeconds(12)
        do {
            Start-Sleep -Milliseconds 300
            $listener = @(Get-NetTCPConnection -State Listen -LocalPort $ProxyPort -ErrorAction SilentlyContinue)
        } while ($listener.Count -eq 0 -and [DateTime]::UtcNow -lt $deadline)
        if ($listener.Count -eq 0) { throw "mitmdump did not begin listening on port $ProxyPort." }
        $listenerPids = @($listener | Select-Object -ExpandProperty OwningProcess -Unique)
        if ($listenerPids.Count -ne 1) { throw "Could not identify one owner for capture proxy port $ProxyPort." }
        $state.proxy_pid = [int]$listenerPids[0]
        Write-CaptureState -State $state

        Invoke-AdbChecked -AdbPath $Adb -DeviceSerial $serial -Arguments @("shell", "mkdir", "-p", $overlay) | Out-Null
        Invoke-AdbChecked -AdbPath $Adb -DeviceSerial $serial -Arguments @("shell", "cp", "-a", "/apex/com.android.conscrypt/cacerts/.", "$overlay/") | Out-Null
        Invoke-AdbChecked -AdbPath $Adb -DeviceSerial $serial -Arguments @("push", $ca, "$overlay/$hash.0") | Out-Null
        Invoke-AdbChecked -AdbPath $Adb -DeviceSerial $serial -Arguments @("shell", "chmod", "0755", $overlay) | Out-Null
        Invoke-AdbChecked -AdbPath $Adb -DeviceSerial $serial -Arguments @("shell", "chmod", "0644", "$overlay/*") | Out-Null
        Invoke-AdbChecked -AdbPath $Adb -DeviceSerial $serial -Arguments @("shell", "chown", "-R", "root:root", $overlay) | Out-Null
        Invoke-AdbChecked -AdbPath $Adb -DeviceSerial $serial -Arguments @("shell", "mount", "--bind", $overlay, "/apex/com.android.conscrypt/cacerts") | Out-Null
        Invoke-AdbChecked -AdbPath $Adb -DeviceSerial $serial -Arguments @("reverse", "tcp:$ProxyPort", "tcp:$ProxyPort") | Out-Null
        foreach ($ip in $ips) {
            Invoke-AdbChecked -AdbPath $Adb -DeviceSerial $serial -Arguments @(
                "shell", "iptables", "-t", "nat", "-A", "OUTPUT", "-p", "tcp", "-d", $ip,
                "--dport", "443", "-m", "owner", "--uid-owner", [string]$uid, "-j", "REDIRECT", "--to-ports", [string]$ProxyPort
            ) | Out-Null
        }
        $state.routing_installed = $true
        Write-CaptureState -State $state

        $filter = (($ips | ForEach-Object { "tcp port 80 and host $_" }) -join " or ")
        $remote = "nohup /system/bin/tcpdump -i any -s 0 -U -w '$devicePcap' '$filter' >'$deviceLog' 2>&1 &"
        Invoke-DeviceShellChecked -AdbPath $Adb -DeviceSerial $serial -Command $remote | Out-Null
        Start-Sleep -Seconds 1
        $tcpdumpProbe = Invoke-AdbProbe -AdbPath $Adb -Serial $serial -Arguments @("shell", "pidof", "tcpdump")
        $tcpdumpPids = @($tcpdumpProbe.Text -split '\s+' | Where-Object { $_ -match '^\d+$' })
        if ($tcpdumpPids.Count -ne 1) { throw "Expected exactly one new device tcpdump process, found $($tcpdumpPids.Count)." }
        $state.tcpdump_pid = [int]$tcpdumpPids[0]
        $state.phase = "bootstrap"
        Write-CaptureState -State $state
        if (-not $NoLaunch) {
            Invoke-AdbChecked -AdbPath $Adb -DeviceSerial $serial -Arguments @("shell", "am", "force-stop", $script:Package) | Out-Null
            Invoke-AdbChecked -AdbPath $Adb -DeviceSerial $serial -Arguments @(
                "shell", "monkey", "-p", $script:Package, "-c", "android.intent.category.LAUNCHER", "1"
            ) | Out-Null
        }
        Write-Host "Capture bootstrap started: $tag"
        Write-Host "Log into the official game and stop in the lobby without performing the target action."
        Write-Host "Then run the same script with -Action ready."
    }
    catch {
        $startFailure = $_.Exception.Message
        $cleanupFailures = @()
        try { Wait-CaptureStateAdbRoot -State $state } catch { $cleanupFailures += $_.Exception.Message }
        if ($cleanupFailures.Count -eq 0) {
            try { Preserve-DeviceCaptureLog -State $state | Out-Null } catch { Write-Warning "Could not preserve the device failure log: $($_.Exception.Message)" }
            try { Stop-OwnedTcpdump -State $state } catch { $cleanupFailures += $_.Exception.Message }
            try { Remove-BootstrapRouting -State $state } catch { $cleanupFailures += $_.Exception.Message }
            try { Remove-ExactDeviceCaptureFiles -State $state } catch { $cleanupFailures += $_.Exception.Message }
        }
        if ($cleanupFailures.Count -ne 0) {
            throw "Capture start failed before game launch. Cleanup did not finish, so active recovery state was retained. Original error: $startFailure. Cleanup error: $($cleanupFailures -join '; ')"
        }
        $state.routing_installed = $false
        $state.phase = "start_failed"
        Write-CaptureState -State $state
        $manifest = Write-ArchivedManifest -State $state -Outcome "start_failed"
        Remove-Item -LiteralPath $script:ActiveStatePath -Force
        throw "Capture start failed before game launch, but this session was automatically cleaned and archived at $manifest. Original error: $startFailure"
    }
}

function Show-CaptureStatus {
    if (-not (Test-Path -LiteralPath $script:ActiveStatePath)) {
        Write-Host "No active official-capture session."
        return
    }
    $state = Read-CaptureState
    $keyReady = $false
    $statusPath = Join-Path ([string]$state.private_dir) "bootstrap_status.json"
    if (Test-Path -LiteralPath $statusPath) {
        try { $keyReady = [bool]((Get-Content -Raw -LiteralPath $statusPath | ConvertFrom-Json).key_ready) } catch { $keyReady = $false }
    }
    $proxyAlive = $null -ne (Get-Process -Id ([int]$state.proxy_pid) -ErrorAction SilentlyContinue)
    $tcpdumpAlive = $false
    try { $tcpdumpAlive = Get-OwnedTcpdumpRunning -State $state } catch { Write-Warning $_.Exception.Message }
    Write-Host "Session: $($state.session_tag)"
    Write-Host "Phase: $($state.phase)"
    Write-Host "ADB target: $($state.device_serial)"
    Write-Host "Game IPv4: $(@($state.game_ips) -join ', ')"
    Write-Host "Fresh packet key ready: $keyReady"
    Write-Host "Owned proxy alive: $proxyAlive"
    Write-Host "Owned tcpdump alive: $tcpdumpAlive"
}

function Set-CaptureReady {
    $state = Read-CaptureState
    if ($state.phase -ne "bootstrap") { throw "The active session is not waiting for bootstrap readiness (phase=$($state.phase))." }
    Wait-CaptureStateAdbRoot -State $state
    $statusPath = Join-Path ([string]$state.private_dir) "bootstrap_status.json"
    if (-not (Test-Path -LiteralPath $statusPath)) { throw "Fresh PreLogin has not been observed yet. Stay in the lobby and retry -Action ready." }
    $status = Get-Content -Raw -LiteralPath $statusPath | ConvertFrom-Json
    if (-not [bool]$status.key_ready -or [int]$status.key_length -ne 16) {
        throw "Fresh PreLogin did not yield a valid 16-byte session key. Check the private proxy logs; do not perform the target action."
    }
    if (-not (Get-OwnedTcpdumpRunning -State $state)) { throw "This session's tcpdump is no longer running." }
    Remove-BootstrapRouting -State $state
    $state.routing_installed = $false
    $state.phase = "capture"
    Write-CaptureState -State $state
    Write-Host "Capture is ready and the game is back on the pure official route."
    Write-Host "Perform only the requested business action, wait for its final screen/response, then run -Action stop."
}

function Stop-Capture {
    $state = Read-CaptureState
    Wait-CaptureStateAdbRoot -State $state
    $sha = ""
    $decoded = $false
    $cleanupFailure = ""
    try {
        Stop-OwnedTcpdump -State $state
        Invoke-AdbChecked -AdbPath ([string]$state.adb) -DeviceSerial ([string]$state.device_serial) -Arguments @(
            "pull", [string]$state.device_pcap, [string]$state.host_pcap
        ) | Out-Null
        if (-not (Test-Path -LiteralPath ([string]$state.host_pcap) -PathType Leaf)) { throw "Host PCAP was not created." }
        $pcap = Get-Item -LiteralPath ([string]$state.host_pcap)
        if ($pcap.Length -lt 24) { throw "Host PCAP is smaller than a valid capture header." }
        $sha = (Get-FileHash -LiteralPath $pcap.FullName -Algorithm SHA256).Hash
        $deviceLogHost = Join-Path ([string]$state.private_dir) "tcpdump.log"
        Invoke-AdbChecked -AdbPath ([string]$state.adb) -DeviceSerial ([string]$state.device_serial) -Arguments @(
            "pull", [string]$state.device_log, $deviceLogHost
        ) | Out-Null
        if (-not $SkipDecode) {
            $keyFile = Join-Path ([string]$state.private_dir) "packet_key.json"
            if (-not (Test-Path -LiteralPath $keyFile)) { throw "Private packet key is missing; use -SkipDecode to collect without decoding." }
            $decodedDir = Join-Path ([string]$state.private_dir) "decoded"
            [System.IO.Directory]::CreateDirectory($decodedDir) | Out-Null
            $decoderLog = Join-Path ([string]$state.private_dir) "decoder.log"
            & $Python (Join-Path $CaptureToolRoot "decode_mff_protocol.py") ([string]$state.host_pcap) `
                --private-dir $decodedDir --summary ([string]$state.safe_summary) --key-file $keyFile *> $decoderLog
            if ($LASTEXITCODE -ne 0) { throw "Offline protocol decode failed. The PCAP and private key were preserved." }
            $decoded = $true
        }
        Remove-ExactDeviceCaptureFiles -State $state
    }
    finally {
        try { Remove-BootstrapRouting -State $state }
        catch {
            $cleanupFailure = $_.Exception.Message
            Write-Warning "Final route cleanup needs attention: $cleanupFailure"
        }
    }
    if ($cleanupFailure) {
        throw "Capture data was preserved, but cleanup did not finish. Active state was retained: $cleanupFailure"
    }
    $manifest = Write-ArchivedManifest -State $state -Outcome "completed" -PcapSha256 $sha -Decoded $decoded
    Remove-Item -LiteralPath $script:ActiveStatePath -Force
    Write-Host "Capture completed: $($state.session_tag)"
    Write-Host "PCAP SHA-256: $sha"
    Write-Host "Manifest: $manifest"
    if ($decoded) { Write-Host "Safe summary: $($state.safe_summary)" }
    Write-Host "Send the session tag (not private files) to the project maintainer."
}

function Abort-Capture {
    $state = Read-CaptureState
    Wait-CaptureStateAdbRoot -State $state
    $failures = @()
    try { Stop-OwnedTcpdump -State $state } catch { $failures += $_.Exception.Message }
    try { Remove-BootstrapRouting -State $state } catch { $failures += $_.Exception.Message }
    try { Remove-ExactDeviceCaptureFiles -State $state } catch { $failures += $_.Exception.Message }
    if ($failures.Count -ne 0) {
        throw "Abort cleanup did not finish; active state was retained: $($failures -join '; ')"
    }
    $manifest = Write-ArchivedManifest -State $state -Outcome "aborted"
    Remove-Item -LiteralPath $script:ActiveStatePath -Force
    Write-Host "Capture aborted and this session's known routes/processes/device files were cleaned."
    Write-Host "Manifest: $manifest"
}

switch ($Action.ToLowerInvariant()) {
    "help" { Show-CaptureHelp }
    "preflight" { Invoke-Preflight }
    "start" { Start-Capture }
    "ready" { Set-CaptureReady }
    "status" { Show-CaptureStatus }
    "stop" { Stop-Capture }
    "abort" { Abort-Capture }
}
