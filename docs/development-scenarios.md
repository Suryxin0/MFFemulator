# 隔离养成验收工具

此工具为原客户端准备可重复的**人工测试起点**，不代表自然游玩已经取得关卡进度、探索点或材料，也不代表潜力开发券等未实现功能已完成。正常游玩数据库、自然成长验收与此工具严格分开。

## 三个场景

| 管理页备注 | 英雄 | 起点 | 可以验收 |
|---|---|---|---|
| `[DEV ONLY] first-potential` | 浩克 | T2、60级、装备20、pg0、搜索完成 | 开发首潜力、强化、60→70材料升级、T3晋升、类型和 ISO‑8 核心养成 |
| `[DEV ONLY] second-potential` | 浩克 | T3、70级、装备25、pg6、搜索完成 | 开发二潜力、强化、70→80材料升级、装备25→30 |
| `[DEV ONLY] third-potential` | 浩克 | T4、80级、装备30、pg12、搜索完成 | 开发第三潜力、强化、80→90对应材料升级 |

账号有足够金币及相关材料。有限堆叠材料只准备两堆；999无上限材料准备100万。五个养成标签所需关卡记录是**工具人工填入**，账号含`developmentScenario.synthetic=true`标记；不是伪装成正常通关、也不会写入你的真实号。没有伪造战斗回执、任务奖励或探索点产出逻辑。

此工具只用于养成独立验收，不证明自然通关或材料来源。ISO‑8 测试物品仅在新建的首潜力夹具中放置；其他夹具不会自动获得。第三潜力夹具以 T4 起步，不等于实际执行过晋升；测试账号 2 的普通 T4 故障应在原目录单独复验。神器等未接入部分不能用夹具证明。

新建首潜力夹具也预置了已觉醒 +4 的强力能源、六星强化 +5 的混乱能源和终极成长能源，可直接用后两者（1+4）复测 +4→+5。旧夹具不会自动增加这些物品。

## 创建、查看、启动

Windows PowerShell 5.1 与 PowerShell 7 均可。先还原和构建；已构建可在脚本后加`-SkipBuild`。

```powershell
cd F:\Codex\MFFemulator
. ./tools/Use-ProjectCache.ps1
dotnet restore MFFemulator.slnx
./tools/Manage-DevelopmentScenario.ps1 -Action Create -DataDirectory F:/Codex/MFFemulator/runtime/development/phase25-growth-test
./tools/Manage-DevelopmentScenario.ps1 -Action Inspect -DataDirectory F:/Codex/MFFemulator/runtime/development/phase25-growth-test -SkipBuild
./tools/Manage-DevelopmentScenario.ps1 -Action Run -DataDirectory F:/Codex/MFFemulator/runtime/development/phase25-growth-test -SkipBuild
```

`Create`只接受新/空目录，拒绝覆盖已有存档。参数不提供原账号库导入路径。

`Run`在前台使用该测试目录监听`127.0.0.1:5080`。若端口已被正式服务占用，它会退出，**不会替你停止已有进程**。工具不操作模拟器、不修改ADB转发/客户端server_info，不改变VPN或代理。使用既有本地接入方式，让原客户端连到测试服务即可；没有准备本地接入时，先按项目既有连接文档操作，不能直接误连官服。

在管理页选择对应`[DEV ONLY]`账号，然后完全退出并重新打开游戏。游戏内昵称仍为`Agent+ID`，**不能仅凭昵称区分数据库**；以启动窗口中的绝对目录和管理页备注为准。不要同时运行正式服务和测试服务占用同一端口。

## 本轮集中验收清单

1. 三个场景分别确认英雄起点、装备和材料数量；不要将人工解锁记作自然通关。
2. 首潜力账号：开发潜力、材料强化、材料升级至当前上限，重复至70级，再进行T3晋升；查看代表英雄及队伍引用。
3. 二/三潜力账号：分别开发、强化、使用对应材料升级，确认`mLv`提高不直接替代实际升级。
4. 普通装备强化/属性变更、英雄类型强化按需同批测试；第三潜力升级材料使用对应材料，不用零经验生体数据代替。
5. 退出游戏、重新登录，再重启测试服务，确认英雄、材料、金币保持。
6. 如果看到异常，保留该测试目录及服务日志再反馈；无需重跑已经通过的999基础堆叠验收。

部分客户端提示或概率结果仍需实机核对；自动测试通过不是以上清单已经通过。

## 快照恢复

```powershell
# 先退出游戏，并用 Ctrl+C 停止该测试服务
./tools/Manage-DevelopmentScenario.ps1 -Action Restore -DataDirectory F:/Codex/MFFemulator/runtime/development/phase25-growth-test -SkipBuild
```

- `Create`保存`initial-snapshot.db`和目录绑定/哈希清单`development-scenarios.json`。
- `Restore`仅处理带有效清单的原目录；先验证快照哈希，再将当前测试库在线备份到`before-restore-*.db`，然后恢复初始起点。
- 正在运行的测试服务持有文件锁，恢复会拒绝；恢复不删除历史备份，也不会覆盖普通无标记目录。
- 初始快照没有准备会话，恢复后的旧客户端会话不能继续使用，应重新登录。
- 不要复制标记文件到正式目录，不要把人工起点导入自然游玩库。需要保留某次实验时保留整个测试目录，而不是反向合并到正式号。

## 直接CLI与验证

```powershell
dotnet tools/MFFemulator.DevTools/bin/Release/net10.0/MFFemulator.DevTools.dll inspect F:/Codex/MFFemulator/runtime/development/phase25-growth-test
pwsh -NoProfile -File tests/Test-DevelopmentScenario.ps1
powershell.exe -NoProfile -File tests/Test-DevelopmentScenario.ps1
```

CLI只包含`create/inspect/restore`，不注册到游戏协议入口。自动测试覆盖三个起点开发潜力、Login投影、会话失效、恢复、外来目录拒绝、快照损坏拒绝、实际测试服务器运行期间锁定；脚本测试仅模拟命令，不操作设备。


## 2026-12-17 接入与动画资源补充

场景表描述当前工具创建的夹具，并不反映已有活动目录的存档。Phase23/24 的高级技能、种子页签和动画已获用户实机确认；新增普通 T4 与 ISO‑8 的验收见[Phase25](phase25-growth-2026-12-17.md)。

`Run`显式传入服务ContentRoot；在默认私有动画目录找到manifest时自动提供BundleEach参数。新增独立连接脚本，`Status`只读配置/转发，必要时建立ADB连接；`Connect -LocalCdn`可设置本机websvr转发和客户端已有cdn.txt覆盖；`Restore`按各自所有权记录撤销。调用前确认DataDirectory是要使用的隔离库。

```powershell
./tools/Set-DevelopmentConnection.ps1 -Action Status -DataDirectory F:/Codex/MFFemulator/runtime/development/my-growth-test
./tools/Set-DevelopmentConnection.ps1 -Action Connect -LocalCdn -DataDirectory F:/Codex/MFFemulator/runtime/development/my-growth-test
```

CDN覆盖不是全资源离线镜像；目前只准备当前表全部动画资源，缺失其他资源会404/no-store。最新自动验证、已做设备改动及待验范围见阶段页。不要为连接故障重建/恢复活动库。

## Phase26 联合夹具

上文的普通 `create` 流程保持原样。本批新增独立 `create-hero-closure` 模式（仍只接受新目录）。三个浩克账号没有预填搜索点，改为准备三段券；另加一个含觉醒、原生 T2/T3、普通装备／类型案例的合并账号。可复用原 `Run/Inspect/Restore`。见[Phase26 联合实机说明](phase26-hero-closure.md)。

### Phase27 制服验收

`create-uniform` 使用全新目录创建一个制服测试账号，预置可验穿脱、芯片、升品券、关联词条和限时券兑换的状态。与普通模式一样，支持 Run、Inspect、Restore；不接收正式库作为输入。详见 [Phase27 测试步骤](phase27-uniform.md)。

### Phase28 乌鲁／奥丁验收

`create-uru` 在空目录创建单账号库，保留已有真实模板装备，只在隔离库加入人工派遣入口与验收耗材。见[Phase28 单账号流程](phase28-uru.md)。

`create-artifact` 在空目录创建神器单账号库，准备人工派遣 4‑2 解锁、不同归属和强化等级的独立神器，以及强化和变更材料。见[Phase29 单账号流程](phase29-artifact.md)；此流程不修改真实通关状态。

### 游戏提示「无网络」

先打开 [本机健康检查](http://127.0.0.1:5080/health)。不通就检查正确的测试服务是否在运行；启动窗口应打印预期隔离库地址。返回 `running` 但游戏仍不通，检查模拟器到本机的转发：

```powershell
$d = 'F:/Codex/MFFemulator/runtime/development/phase28-uru' # 换成当前测试目录
./tools/Set-DevelopmentConnection.ps1 -Action Status -DataDirectory $d
# localForward 为 false 且本机配置没有冲突时，补回转发：
./tools/Set-DevelopmentConnection.ps1 -Action Connect -LocalCdn -DataDirectory $d
```

然后完全退出游戏并重开。本轮就遇到过本机健康检查正常、但 ADB 反向转发丢失，补回后恢复。无需开 VPN、清客户端数据、创建新库或恢复快照。遇到端口或配置冲突，保留状态输出并排查，不强行覆盖。

## 特殊装备与漫画卡独立档

已有验收目录及步骤见[特殊装备／C.T.P.](phase30-special-equipment.md)和[漫画卡](phase31-comic-card.md)。两批数据不合并。对任一批重新创建时，指定尚未使用的新目录：

```powershell
./tools/Manage-DevelopmentScenario.ps1 -Action Create -Scenario SpecialEquipment -DataDirectory ./runtime/development/special-equipment-new -SkipBuild
./tools/Manage-DevelopmentScenario.ps1 -Action Create -Scenario ComicCard -DataDirectory ./runtime/development/comic-card-new -SkipBuild
```

也可选 Base（默认）、HeroClosure、Uniform、Uru、Artifact。场景选项只用于 Create，不会修改旧目录；已有目录仍通过 Inspect/Run/Restore 指定，创建不会覆盖非空目录。两宿主离线工具测试通过；不等同实机连通。

新建 ComicCard 场景包含合成、品质变换和精工材料、以及一星和六星二次精工券。此前已创建的旧漫画卡测试档保持原样。集中验收使用 `runtime/development/phase31-comic-card-v2`。

## 本地服与官服之间切换

ADB reverse 仅把模拟器的 18080 端口转到电脑 5080，不会自动改变客户端使用哪个服务器。切服同时涉及 `server_info.txt`（游戏服务器选择）与 `cdn.txt`（本地资源覆盖）。只断转发而保留本地指向，客户端仍会连本机并提示无网络。

- **切回官服**：完全退出游戏；用 `Set-DevelopmentConnection.ps1 -Action Restore -DataDirectory <当初创建本地连接的独立档目录>` 撤销脚本拥有的设置；对同一目录运行 `-Action Status`。一般应为 `localConfig=false`、`localForward=false`、`localCdn=false`，然后重开游戏。若脚本说没有拥有的改动、报告冲突，或任一标志仍为 true，不要手删或清应用数据。先核对哪个目录拥有连接；这与要玩的存档目录可以不同。
- **切回本地服**：先让预期的独立档服务在电脑 5080 运行，确认 `http://127.0.0.1:5080/health` 可读；退出游戏，用该独立档目录执行 `Set-DevelopmentConnection.ps1 -Action Connect -LocalCdn`。用 `Status` 确认三项为 true 后重开游戏。电脑健康检查不通时，先处理服务，不要反复重建转发。
- 以上 Restore 指的是 **Set-DevelopmentConnection.ps1** 的连接撤销，不是 **Manage-DevelopmentScenario.ps1** 的快照恢复。切换连接不重置存档、不需要开 VPN；如果三项已脱离本地而官服仍报无网络，另查模拟器外网或官服状态。
