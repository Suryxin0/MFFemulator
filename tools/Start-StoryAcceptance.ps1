param(
    [ValidateSet('Run', 'Restore')][string]$Action = 'Run',
    [string]$Adb = 'F:\Software\MuMuPlayer\nx_main\adb.exe',
    [string]$DeviceSerial = '127.0.0.1:16384'
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
. (Join-Path $PSScriptRoot 'Use-ProjectCache.ps1')
. (Join-Path $PSScriptRoot 'capture/_mumu-common.ps1')
$stageDirectory = Join-Path $projectRoot 'runtime/m3-20261216-story'
$statePath = Join-Path $stageDirectory 'device-connection.json'
$deviceConfig = '/sdcard/Android/data/com.netmarble.mherosgb/files/server_info.txt'
$configSource = Join-Path $projectRoot 'research/private/12.4.1/server_info.txt'
$serverDirectory = Join-Path $projectRoot 'src/MFFemulator.Server'
$serverDll = Join-Path $serverDirectory 'bin/Release/net10.0/MFFemulator.Server.dll'

function Adb-Checked([string[]]$Arguments) {
    Invoke-AdbProcessChecked -AdbPath $Adb -Arguments (@('-s', $DeviceSerial) + $Arguments)
}

function Restore-Connection {
    if (-not (Test-Path -LiteralPath $statePath)) { return }
    $owned = Get-Content -LiteralPath $statePath -Raw | ConvertFrom-Json
    if ($owned.serial -ne $DeviceSerial) { throw '连接记录属于其他设备，未执行恢复。' }
    $hash = ((Adb-Checked -Arguments @('shell', "if [ -f $deviceConfig ]; then sha256sum $deviceConfig; else echo absent; fi")) -join '').Trim()
    if ($hash -ne 'absent' -and -not $hash.StartsWith($owned.sha256, [StringComparison]::OrdinalIgnoreCase)) {
        throw '设备配置与本次记录不同，未覆盖或删除。'
    }
    Adb-Checked -Arguments @('shell', 'am', 'force-stop', 'com.netmarble.mherosgb') | Out-Null
    if ($hash -ne 'absent') { Adb-Checked -Arguments @('shell', 'rm', $deviceConfig) | Out-Null }
    $reverse = (Adb-Checked -Arguments @('reverse', '--list')) -join "`n"
    if ($reverse -match 'tcp:18080\s+tcp:5080') {
        Adb-Checked -Arguments @('reverse', '--remove', 'tcp:18080') | Out-Null
    }
    Remove-Item -LiteralPath $statePath
    Write-Host '本次客户端接入已恢复；验收存档和日志保留。'
}

$DeviceSerial = Resolve-MumuAdbSerial -AdbPath $Adb -DeviceSerial $DeviceSerial
if ($Action -eq 'Restore') { Restore-Connection; return }
if (Test-Path -LiteralPath $statePath) { throw '发现未恢复的验收连接，请先执行 -Action Restore。' }
if (Get-NetTCPConnection -LocalPort 5080 -State Listen -ErrorAction SilentlyContinue) {
    throw '5080 已被占用，请先确认已有服务的用途。'
}
if (-not (Test-Path -LiteralPath $configSource)) { throw '缺少本机 E12 已验证的 server_info.txt，位置见阶段文档。' }
$configHash = (Get-FileHash -LiteralPath $configSource -Algorithm SHA256).Hash
if ($configHash -ne 'AE028DD33637B54EE3BAFB5EE103032924761AB012902392330388A397CD98E5') {
    throw '本机接入配置哈希与 E12/E19 记录不符。'
}
$present = (Adb-Checked -Arguments @('shell', "if [ -f $deviceConfig ]; then echo present; else echo absent; fi")) -join ''
if ($present.Trim() -ne 'absent') { throw '设备已有连接配置，未覆盖。' }
$existingReverse = (Adb-Checked -Arguments @('reverse', '--list')) -join "`n"
if ($existingReverse -match '\btcp:18080\b') { throw '18080 已有 ADB 转发，未修改。' }

Push-Location $projectRoot
try {
    dotnet build MFFemulator.slnx -c Release --no-restore --verbosity quiet
    if ($LASTEXITCODE -ne 0) { throw '构建失败。' }
    if (-not (Test-Path -LiteralPath (Join-Path $stageDirectory 'mff.db'))) {
        dotnet tools/MFFemulator.AccountImport/bin/Release/net10.0/MFFemulator.AccountImport.dll `
            content/12.4.1/starter-template.json $stageDirectory 'M3剧情A'
        if ($LASTEXITCODE -ne 0) { throw '验收账号初始化失败。' }
    }
    # Ownership is persisted before the first device mutation, so an interrupted
    # run can use -Action Restore without guessing which configuration to delete.
    @{serial=$DeviceSerial;sha256=$configHash;dataDirectory=$stageDirectory;createdAt=[DateTimeOffset]::Now.ToString('o')} |
        ConvertTo-Json | Set-Content -LiteralPath $statePath -Encoding utf8
    try {
        Adb-Checked -Arguments @('shell', 'am', 'force-stop', 'com.netmarble.mherosgb') | Out-Null
        Adb-Checked -Arguments @('push', $configSource, $deviceConfig) | Out-Null
        Adb-Checked -Arguments @('reverse', 'tcp:18080', 'tcp:5080') | Out-Null
        Write-Host '看到 Now listening 后，手动打开原实例游戏，完成文档整段验收。管理页 http://127.0.0.1:5080'
        Write-Host '服务在本窗口前台运行；结束时 Ctrl+C。若连接未自动恢复，再运行本脚本 -Action Restore。'
        Set-Location $serverDirectory
        & dotnet $serverDll --MFF:DataDirectory $stageDirectory --urls http://127.0.0.1:5080 2>&1 |
            Tee-Object -FilePath (Join-Path $stageDirectory 'server.log') -Append
    }
    finally { Restore-Connection }
}
finally { Pop-Location }
