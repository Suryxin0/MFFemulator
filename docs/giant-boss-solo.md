# Phase54 追加 · 巨型首领大战单人联测

Android 12.4.1 build 280093，静态表来自 20261216 补丁，巨型首领内容格式为 2。开发基线 a2bcd8e，沿用迁移 20261220135218_FriendPointGifts。主服务内置 C# 房间端，账号、对局与奖励保存在当前运行目录的 SQLite 数据库。

## 本机启动

先按[隔离场景](development-scenarios.md)准备本地配置、资源和独立存档。本轮联测目录 `phase54-csharp-play` 是 `phase52-acceptance` 的 SQLite 一致性副本。以下示例在项目根目录的 PowerShell 执行，需要已还原的 .NET 依赖。用 `MFF:GiantBoss:Enabled` 随主服务启用房间，运行只需发布目录、版本资源和隔离存档。

```powershell
. ./tools/Use-ProjectCache.ps1
$bundle = (Resolve-Path research/private/12.4.1/bundle-each).Path
$data = (Resolve-Path runtime/development/phase54-csharp-play).Path
$out = Join-Path $PWD '.local/phase54-csharp/publish'
dotnet publish src/MFFemulator.Server -c Release --no-restore -o $out
if ($LASTEXITCODE -ne 0) { throw 'Publish failed' }
dotnet "$out/MFFemulator.Server.dll" --contentRoot $out --urls http://127.0.0.1:5080 `
  --MFF:DataDirectory $data --MFF:BundleEachDirectory $bundle --MFF:BundleEachManifest "$bundle/manifest.json" `
  --MFF:GiantBoss:Enabled true
```

房间只监听本机回环，默认端口 10015。MuMu 本机配置与本地 CDN 已生效的情况下，另开终端查看对应设备的 `adb reverse --list`。缺失时仅对该设备添加 `reverse --no-rebind tcp:18080 tcp:5080` 及 `reverse --no-rebind tcp:10015 tcp:10015`。结束时先退出游戏，核对后只移除本次新增的映射。不要覆盖其它实例的映射。

## 规则和边界

- 从「创建大厅」进入单人房。房间服务验证本地临时凭据及账号代次，向主服务报告成员、队伍、准备状态及结束事件。AI、快速匹配、多人联机及聊天待后续实现。
- 从 [提取脚本](../tools/extract_giant_boss_content.py) 生成的 [当版表](../content/12.4.1/giant-boss-content.json.gz) 格式为 2，含 84 行、28 个单人入口。开战消耗 25 体力，额外奖励每份按难度消耗 35／35／40／40 助燃点。已确认失败或主动退出退还助燃点。单纯断开连接不推定胜负。未完成战斗跨服务重启恢复和断线重连待补。
- 开战以房间对局标识去重，结算按账号、代次和对局回执重放。只有收到房间结果才结算。胜利更新材料、日限额、使用英雄、神盾局经验、任务与符合条件的通行证进度。
- [本地选择](rebuild-plan.md)包括同位置等权、每周每档轮换五名英雄，合资格时常规轮 10% 额外奖励。档案 10340002 独立按每胜 10% 抽一次。以上仍待原版证据核对。

## 旧 Python 房间版实机记录

MuMu 隔离档已实测从选择阵容进入单人房。首次点击「战斗开始」后收到通用错误，服务端未创建对局，未扣资源。调整编号匹配和选队字段解析后，原版已完成单人关卡 410312 的战斗和胜利结算。消耗 25 体力、0 助燃点，实际发放一轮。与隔离库起点比较，10 种道具数量和 15,262 金币完全符合回执，记录了三名已用英雄和四组限额。

重登后完成行星吞噬者 410212，消耗 25 体力、35 助燃点。第二局的两轮金币分别为 13,039 和 13,862，画面合计 26,901。两局共 13 种道具的增量和 42,163 金币在结算时与回执一致，累计六名已用英雄、五组限额。原版结算动画从 rewardCnt 开始，每展示一轮减一，全部展示完显示 0。两局回执和每日记录在服务重启后保留。

行星吞噬者第一、四格空白源于轮换选入仅有三、四阶的英雄。客户端按难度的 synergeTier、synergeGrade 和当前制服取形态，未拥有时用默认制服。改为按准确形态轮换，取消用基础等级上限过滤高难度，合资格判断按难度核对实际阶级、星级、觉醒和等级。四档默认形态分别有 285、285、289、138 个候选。用户重进房间确认头像正常。选择英雄后仍按既定本地参战规则判定额外奖励，原版实际概率和单纯持有是否足够待证。

本次为隔离档实机，不代表自然解锁。失败、取消退款、随机奖励命中、任务和通行证联动只做自动验证。实机未覆盖所有首领的实际战斗、全档自然进度、断线重连及房间内连续再战。

## C# 房间版复验

本机串行运行，巨型首领专项 10/10、关联回归 6/6，Release 发布成功。专项使用真实回环 TCP 和 HTTP 路由，覆盖选队、两阶段加载、取胜和入账、全员阵亡、超时、失败退款、重试与重启后的结算回执。领域回归同时覆盖事务失败回滚、日切、账号和代次。测试记录在 `.local/phase54-csharp/results/`。全量及新版自然解锁未测。

原版点击「创建大厅」曾在 TCP 连接建立后、房间登录前断开。C# 启动消息少一个保留字段，补齐后原版完成房间登录、建房和开战。当前房间端也补齐了旧版支持的 zlib 压缩消息，并在 TCP 专项中验证。

MuMu 原版在 `phase54-csharp-play` 完成 410313 单人胜局，用户确认结算画面正常。日志记录房间胜利和 `FinishWorldRaidMulti`。SQLite 完整性校验通过，实扣 25 体力和 160 助燃点，发放五轮奖励。与起始库核对，14 种道具数量及 79,262 金币增量均与回执相符，回执保存三名出战英雄、四组日限额。该实机使用隔离副本。

本次原版复验覆盖建房、开战、胜利结算和入账。第二阶段加载、失败退款和重启回执已自动通过，未单独录取这些路径的新版实机结果。自然解锁、单纯断开后的重连、房内连续再战仍待验证。
## 专项回归

```powershell
. ./tools/Use-ProjectCache.ps1
dotnet test tests/MFFemulator.Tests -c Release --no-restore -m:1 --filter 'FullyQualifiedName~GiantBoss'
```
