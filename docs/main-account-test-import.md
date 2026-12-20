# 最新大号采集与本地测试档

目标是把采集当时的大号玩法状态导入一个独立的本地账号，供 12.4.1 测试游玩。记录采集日期、客户端版本和构建号。每次采集放在独立批次，旧快照可用于比对导入行为。

后续测试使用从 2026-12-16 E17 源快照重建的独立验收档。当前范围、验证结果和基线备份见 [E17 大号验收档与 GM 装备定制](phase51-e17-gm-equipment.md)。

## 采集和交接

1. 将最新玩法资料放入 `research/private/main-account/intake/`。有游戏玩法数据文件时，保留原文件及格式说明。只有正常游戏界面可用时，按下表保存截图或填写可见数值。尽量在同一登录时段记录，避免中途领奖、消费或换装使各页状态对不上。
2. 先收集基础玩法数据，再记录这轮要测的专项。交接时标明已经覆盖的页、未看到的页和官方客户端版本。提交给导入工具的是只含玩法数据的副本，存放在私有目录。
3. 按源文件的字段和目标 12.4.1 的目录建立映射。英雄、装备及道具先核对稳定编号，含糊的名称或未确认的跨版条目标为待核查。截图只能用于还原界面可核实的状态。缺少实际记录的字段保持未知，官方社交状态和历史成绩也需单独核实本地映射。

| 顺序 | 采集项目 | 需要核对的内容 |
| --- | --- | --- |
| 01 | 玩家资料和资源 | 神盾局等级与经验、特工等级、各余额、背包容量 |
| 02 | 英雄和编队 | 已拥有英雄、阶级、等级、星级、技能、制服及各编队。优先记录准备实机测试的英雄和队伍 |
| 03 | 背包和装备 | 道具数量、卡片、ISO-8、特殊装备、神器与穿戴归属。需要验证装备时保留完整属性页 |
| 04 | 关卡和解锁 | 剧情、派遣、世界首领等已实际到达的进度，以及本轮要验证的玩法入口 |
| 05 | 本轮专项 | 时间线、彼界及团队战阵容，神盾局存档与每日任务状态。需要比对赛季和联盟玩法时记录当前期次及已显示的本人进度 |

## 导入与验收

将已核清的玩法资料整理成 [AccountTemplate](../src/MFFemulator.Game/Accounts/AccountTemplate.cs)。现有导入器接收货币、英雄、背包和按名称保存的玩法状态，建立新的本地账号。其他资料需先核实读取和持久化路径，再决定是否能正式导入。采集文件与正式运行库分开存放。

在 PowerShell 从项目根目录运行。使用核验过的 `account-template.json`，并为每次导入创建新目录。

```powershell
. ./tools/Use-ProjectCache.ps1
$inputPath = Join-Path (Get-Location).Path 'research/private/main-account/intake/account-template.json'
$testPath = Join-Path (Get-Location).Path ('runtime/development/main-account-latest-' + (Get-Date -Format 'yyyyMMdd-HHmmss'))
if (-not (Test-Path -LiteralPath $inputPath -PathType Leaf)) {
    throw 'Missing validated account-template.json.'
}
New-Item -Path $testPath -ItemType Directory -ErrorAction Stop | Out-Null
dotnet run --project tools/MFFemulator.AccountImport -c Release -- $inputPath $testPath 'Main account - local test'
if ($LASTEXITCODE -ne 0) {
    throw 'Account import failed. Keep the isolated directory for review.'
}
```

先离线对比导入前后余额、英雄、背包及所需进度，再用空闲回环端口启动和重启，核对 SQLite 完整性及账号选择。原版实机首次验证大厅、英雄详情、装备与阵容；再走一项实际消耗或发奖的玩法，重登确认变动。测试期间保留输入快照，需回到采集时点可从同一输入另建测试档。

## 首次导入演练（历史）

用 2026-12-16 已保存的 E17 玩法快照验证了当前 Release 导入器。隔离档包含 6 项余额、278 名英雄、1,367 条背包记录和 8 个进度片段。4 个目录未识别的定义保留原值；导入器按既有逻辑重置本地账号的七个时间锚点。两次服务启动和重启后的逐行数据一致，SQLite 完整性、外键、账号选择和管理页检查通过。最新样本和原版端验收待进行。
