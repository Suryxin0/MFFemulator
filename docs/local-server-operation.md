# MuMu 和 Android 手机本地服操作手册

这份流程适用于本项目的各个版本。切换版本时，使用配套的客户端、服务端、资源清单和测试档。ADB 转发方式相同。仓库自带的连接脚本使用当前项目配置，换版本后先核对它使用的配置文件。

## 1. 连接 MuMu

启动 MuMu，等 Android 到桌面。在操作游戏连接的 PowerShell 窗口执行这一段。新开窗口后要重新执行。

```powershell
Set-Location 'F:/Codex/MFFemulator'
$adb = 'F:/Software/MuMuPlayer/nx_main/adb.exe'
$serial = '127.0.0.1:16384'
& $adb connect $serial
& $adb devices -l
```

上面是这台电脑的默认路径和端口。换模拟器实例时，用该实例的 ADB 地址。看到目标设备显示 `device` 再继续。若显示 `offline`，运行 `& $adb disconnect $serial`，再重新连接。

## 2. 启动或关闭本地服

另开一个 PowerShell 窗口，执行下面的命令。示例已填入 12 月 16 日 E17 大号的新验收档。要继续其他本地账号的进度，将 `$dataDir` 换成对应存档目录。

```powershell
Set-Location 'F:/Codex/MFFemulator'
. ./tools/Use-ProjectCache.ps1

$dataDir = 'F:/Codex/MFFemulator/runtime/development/phase51-e17'
if (-not (Test-Path (Join-Path $dataDir 'mff.db'))) { throw '找不到现有存档，请核对路径。' }
$bundleDir = (Resolve-Path 'research/private/12.4.1/bundle-each').Path
$manifest = Join-Path $bundleDir 'manifest.json'

dotnet run --project src/MFFemulator.Server -c Release --no-launch-profile -- --urls http://127.0.0.1:5080 --MFF:DataDirectory $dataDir --MFF:BundleEachDirectory $bundleDir --MFF:BundleEachManifest $manifest
```

服务启动后，打开管理页选 `E17 2026-12-16 acceptance`，打开健康检查确认显示 `running`。结束测试时，在启动窗口按 **Ctrl+C**。下次用同一个 `$dataDir`，资源和进度会保留。要回到 E17 验收起点，请用对应的基线备份。 [管理页](http://127.0.0.1:5080/) · [物品与资源](http://127.0.0.1:5080/Items) · [装备定制](http://127.0.0.1:5080/Equipment) · [健康检查](http://127.0.0.1:5080/health)

若提示 5080 被占用，先看管理页是否已经在运行正确的存档。需要查后台进程时，可运行 `Get-NetTCPConnection -LocalPort 5080 -State Listen` 看 PID，再到任务管理器确认。

## 3. 在本地服和官服之间切换

启动 MuMu，完整退出游戏。下面每条命令都可以从任意 PowerShell 窗口直接复制，脚本会用本机默认 ADB 地址。命令里的 `phase34-mailbox-agent` 是连接记录目录，账号存档由第 2 节的 `$dataDir` 决定。

**切到本地服**，先启动服务，再执行这条。

```powershell
& 'F:/Codex/MFFemulator/tools/Set-DevelopmentConnection.ps1' -Action Connect -LocalCdn -DataDirectory 'F:/Codex/MFFemulator/runtime/development/phase34-mailbox-agent'
```

**切回官服**，执行这条。它会恢复脚本设置的游戏服务器、资源地址和转发。

```powershell
& 'F:/Codex/MFFemulator/tools/Set-DevelopmentConnection.ps1' -Action Restore -DataDirectory 'F:/Codex/MFFemulator/runtime/development/phase34-mailbox-agent'
```

**检查当前连接**，执行这条。本地服时 `localConfig`、`localForward`、`localCdn` 应均为 `true`。恢复官服后应均为 `false`。确认后再打开游戏。换电脑或 MuMu 实例时，使用对应的连接记录目录，并按需加上 `-Adb` 和 `-DeviceSerial`。

```powershell
& 'F:/Codex/MFFemulator/tools/Set-DevelopmentConnection.ps1' -Action Status -DataDirectory 'F:/Codex/MFFemulator/runtime/development/phase34-mailbox-agent'
```

日常切服使用 `Set-DevelopmentConnection.ps1`。另一个工具 `Manage-DevelopmentScenario.ps1 -Action Restore` 会恢复存档快照。

## 4. 重启后只补 ADB 转发

转发是 **模拟器 18080 → 电脑 5080**。MuMu 崩溃或重启后，若游戏仍指向本地服，先执行第 1 节，然后检查转发。

```powershell
& $adb -s $serial reverse --list
```

列表里没有 `tcp:18080 tcp:5080` 时，执行下面这条，再检查一次。

```powershell
& $adb -s $serial reverse --no-rebind tcp:18080 tcp:5080
```

要单独撤销这条转发，执行 `& $adb -s $serial reverse --remove tcp:18080`。要切回官服，走第 3 节。

如果 `adb connect` 打印用法，或 `reverse --list` 提示未知命令，从第 1 节开始确认 `$serial` 已赋值。若 MuMu 使用 Vulkan 闪退，可以改选 OpenGL、重启 MuMu，然后用同一关对照测试。

## 5. 连接 Android 手机

手机和电脑连同一个局域网。打开手机的「开发者选项 → 无线调试」。电脑换过、首次连接或手机已忘记此电脑时，点「使用配对码配对设备」，保持弹窗打开，执行下面三行。

```powershell
$adb = 'F:/Software/MuMuPlayer/nx_main/adb.exe'
$pair = Read-Host '输入配对弹窗显示的完整 IP:端口'
& $adb pair $pair
```

PowerShell 提示输入地址时，填完整地址（例如 `192.168.1.16:41521`）。等 ADB 显示 `Enter pairing code:`，再输入弹窗里的六位码。配对提示 `protocol fault` 时，重新打开配对弹窗，用新地址和新码再试一次。

配对完成后，回到手机的「无线调试」首页。先看 `adb devices -l`。如果手机已经以 `adb-…._adb-tls-connect._tcp` 开头的名称显示为 `device`，直接把第一列完整赋给 `$phone`，即可跳过 `adb connect`。如果列表中还没有手机，执行下面几行，输入首页的**当前**完整 IP 和端口。

```powershell
$adb = 'F:/Software/MuMuPlayer/nx_main/adb.exe'
$phone = Read-Host '输入无线调试首页显示的完整 IP:端口'
& $adb connect $phone
& $adb devices -l
```

`Read-Host` 引号里的文字只是提示，直接按回车会令 `$phone` 为空。也可直接赋值，例如 `$phone = '192.168.1.16:34917'`，其中端口以手机当前显示为准。用以下命令核对第一列指向的确实是手机。USB 调试也使用设备列表中的第一列。

```powershell
& $adb -s $phone shell getprop ro.product.model
```

## 6. 手机切到本地服

按第 2 节启动本地服，确认健康检查显示 `running`，在管理页选好账号。完整退出手机游戏，再在刚连上 ADB 的 PowerShell 窗口运行。

```powershell
$phoneConnection = 'F:/Codex/MFFemulator/runtime/development/phase37-war'
& 'F:/Codex/MFFemulator/tools/Set-DevelopmentConnection.ps1' -Action Connect -LocalCdn -DataDirectory $phoneConnection -Adb $adb -DeviceSerial $phone
```

看到 `Verified device localhost:18080 -> PC localhost:5080` 后打开游戏。手机通过 ADB 把手机的 `18080` 转到电脑的 `5080`。`phase37-war` 用来找上次的手机连接记录，游玩的存档由第 2 节启动服务时的 `$dataDir` 决定。

如果中途断开无线调试，游戏可能显示「无网络」。要继续玩本地服，重新连 ADB，用当前地址检查转发。若之前的连接记录仍绑定旧地址，先按第 7 节恢复，再执行本节的 `Connect`。

## 7. 手机切回官服

关掉无线调试后，转发可能已经消失，游戏仍会读取之前写入的本地服务器和资源地址。**先保持或重新连上 ADB，再恢复配置，最后关无线调试。** 用第 5 节连手机，完整退出游戏，在同一 PowerShell 窗口执行。

```powershell
$phoneConnection = 'F:/Codex/MFFemulator/runtime/development/phase37-war'
$connectionTool = 'F:/Codex/MFFemulator/tools/Set-DevelopmentConnection.ps1'
& $connectionTool -Action Restore -ReconnectedDevice -DataDirectory $phoneConnection -Adb $adb -DeviceSerial $phone
& $connectionTool -Action Status -DataDirectory $phoneConnection -Adb $adb -DeviceSerial $phone
```

`-ReconnectedDevice` 适用于同一部手机更换无线端口或改用 USB。恢复后的状态应显示**手机的 `serial`**、`configHash` 和 `cdnHash` 均为 `absent`，并且 `localForward` 为 `false`。手机型号、序列号和状态都对上后，在 Android 的应用信息里结束游戏进程，关掉无线调试，再打开游戏。电脑上的本地服可以继续运行。

若连接记录已经丢失，先确认 `$phone` 的设备型号，再用以下两行恢复。该入口校验两个文件的内容和 18080 端口的映射，遇到其它配置会停下来。仍然使用手机的 `phase37-war` 目录，MuMu 用自己的目录。

```powershell
& $connectionTool -Action Restore -RecoverLocalOverrides -DataDirectory $phoneConnection -Adb $adb -DeviceSerial $phone
& $connectionTool -Action Status -DataDirectory $phoneConnection -Adb $adb -DeviceSerial $phone
```

若已确认是手机、两个文件均为 `absent` 且本地转发已撤，仍进不去官服，先用手机流量试一次，再记录卡在哪个界面和完整错误提示。恢复连接无需清除游戏数据。
