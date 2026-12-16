# MFFemulator

面向《漫威未来之战》12.4.1 的私服项目，首期供个人本机游玩。目标是让原版客户端连接自建服务端，实际运行玩法并独立保存账号和进度。技术栈为 C#、.NET 10 LTS、ASP.NET Core、EF Core 和 SQLite。

## 当前进度

账号管理已实现建号、管理备注、下次登录账号选择、重置前完整数据库备份、事务回滚、账号隔离和持久化游戏会话。管理网页已经通过实际浏览器检查。

协议入口已覆盖 GetStoryInfo、StartStory、FinishStory、ChangeDeck、EnhanceSkill，以及 GetVersion、PreLogin、CheckAccount、IamAlive、Login、Login2 和 SyncData、RenewData、AttendanceInfo、ViewEnhancedHeroRank、GetAchievementList、ChangeNMSCommonLog。账号余额、角色、背包和已归属进度从 SQLite 投影。50 项 .NET 测试覆盖加密 multipart HTTP 请求、账号隔离、服务重启后的投影、重置失效、旧剧情存档升级、备份恢复和新号可见状态。另有 12 项 Python 离线及内容测试和 5 项抓取工具测试。

剧情战斗及回执已迁入独立表，登录不再加载全部战斗历史；下次启动自动备份并转换旧存档，所有历史回执保留。真实验收库副本核对通过，热点剧情JSON从60,507字节降至709字节，原运行库尚未升级。使用与恢复见[剧情存储升级](docs/story-storage-migration.md)。此阶段未增加新章节或材料成长，下一阶段集中实机验收。

12.4.1 客户端已通过本地服务进入可操作主页、队伍和钢铁侠详情。A/B/A切换、背包、重登和服务重启已通过用户实机验收；普通剧情1-1开战、结算、队伍保存、首通奖励唯一性及重登/服务重启后的关卡解锁已通过用户实机验收；普通第一章三关、队伍保存、首通奖励和基础普通技能升级，以及重登/服务重启持久化均已通过用户实机验收，见[成长验收记录](docs/m3-growth-acceptance.md)。M3最小可玩切片完成，后续章节、材料技能、任务与时间周期尚未完成。当前新号模板来自 E16：用户指定游客号的 12.4.1 实际 Login/Login2，含六名角色、两条背包记录和八项进度。其他运营响应仍有旧版兼容值，日历语义需继续核对。账号昵称暂用 `Agent{账号ID}`，公告、邮箱提示和已确认社交身份使用空状态。签到只返回兼容状态，任务列表尚有旧版基线。

启动使用E18当前12.4.0资源清单，1,029条记录的名称、大小及MD5均与设备实际12.4.1资源匹配。旧E13清单有8项过时，曾导致19.79MB更新提示，现已修复。直接请求 `ver=12.4.1` 得到空清单，会触发标题页 `JSON_00000002`。未实现操作通过 HTTP 200 返回加密游戏错误 `err=1`，供客户端进入错误回调。

完整目标见 [重建方案](docs/rebuild-plan.md)，资料来源与缺口见 [证据索引](research/evidence-inventory.md)，协议适配依据见 [协议规格](research/protocol.spec.yaml)。

2026-12-16 已完成工作区审查和独立复验，详见[项目审查报告](docs/project-review-2026-12-16.md)。随后已完成M2主验收和当前大号采集，详见[本轮交接](docs/session-2026-12-16.md)。第一章及基础成长已通过，见[M3验收记录](docs/m3-story-acceptance.md)；本轮已核对[开发审查建议](docs/review-followup-2026-12-16.md)，新增公开文件CI及迁移一致性检查，修复排名响应英雄组固定值；重复请求因果与评分计算仍待核实。

## 运行

安装 .NET 10 SDK，在仓库根目录运行以下命令。

```powershell
. ./tools/Use-ProjectCache.ps1
dotnet restore
dotnet tool restore
dotnet build
dotnet test
dotnet run --project src/MFFemulator.Server -- --MFF:DataDirectory=F:/Codex/MFFemulator/runtime
```

打开管理网页 <http://127.0.0.1:5080>。首次启动自动应用数据库迁移。`/health` 返回进程状态和目标版本。

`MFF:DataDirectory` 支持命令行参数或 `MFF__DataDirectory` 环境变量。相对路径按 ASP.NET Core 内容根目录解析。通过上述项目命令启动时，省略该参数会使用 `src/MFFemulator.Server/runtime`。建议采用绝对路径，便于定位账号数据。

数据目录内的 `mff.db` 保存所有账号、选定账号、会话、剧情战斗回执和管理操作记录，`backups/` 保存重置及旧剧情数据转换前的完整备份。模板和兼容响应位于 `content/12.4.1`，构建和发布时会复制到输出目录。

## 外网与VPN

本地服务不转发官服：GetVersion读取本地固定清单，登录和已实现玩法使用本地SQLite。按验收脚本接入后，客户端 `127.0.0.1:18080` 经ADB转发到电脑 `127.0.0.1:5080`，该链路不需要VPN或互联网。当前资源清单与已安装资源匹配；没有每次登录都向官服索取更新信息的服务端代码。

关闭VPN与完全断网不同。原客户端仍含官方网页、CDN及第三方SDK分支；资源缺失/按需下载或外部功能可能需要外网，目前未完成全断网冷启动实机验收，不能保证全客户端所有功能离线可用。日常本地开发和已有玩法测试无需默认开启VPN；确需官服采集或特殊网络操作时提前说明。

使用 `./tools/Start-StoryAcceptance.ps1` 建立本地接入。脚本退出会恢复官方入口，之后直接打开游戏不能假定仍连私服；也不能在模拟器中关闭网络接口来代替切断外网，因为可能影响游戏联网状态判断。开发依赖首次下载、GitHub同步和对话服务自身需要可用互联网，与私服核心运行是不同需求。

新窗口接续见[Phase13交接](docs/handoff-2026-12-16-phase13.md)。

## 账号管理

创建第一个账号后自动选中，后续可以创建并选择其他账号。管理备注供网页识别账号。每次 PreLogin 绑定当时选定的账号，后续请求按会话读取该账号。会话令牌、包密钥和账号代次保存在数据库中，支持重启恢复。

重置保留账号标识及管理备注，从当前模板重建目标账号状态，递增账号代次并使该账号的既有会话失效。管理写操作和重置备份在单进程内串行执行。接入玩法写操作时需把事务与账号代次检查纳入同一协调路径。

## 备份恢复

每次重置前通过 SQLite 在线备份 API 生成完整数据库副本。恢复该副本会将所有账号、选定账号及内部会话一起恢复到备份时刻。

1. 停止服务。
2. 新建一个空数据目录，例如 `F:/Codex/MFFemulator/runtime/restored`。
3. 将所选 `before-reset-*.db` 复制到新目录，并命名为 `mff.db`。
4. 使用 `--MFF:DataDirectory=F:/Codex/MFFemulator/runtime/restored` 启动服务。
5. 在管理网页核对账号列表、选定账号与数据，再继续使用。

恢复到新目录可以同时保留原目录和其 SQLite 日志文件，便于核查。测试已覆盖备份文件复制后重新打开、旧数据核对和 `PRAGMA integrity_check`。

## 结构与开发

| 路径 | 职责 |
| --- | --- |
| `src/MFFemulator.Server` | 启动、HTTP 入口、版本协议适配、Razor Pages |
| `src/MFFemulator.Game` | 账号及玩法状态、用例接口 |
| `src/MFFemulator.Infrastructure` | EF Core/SQLite、迁移、模板加载、账号管理持久化 |
| `tests/MFFemulator.Tests` | 事务、账号隔离、恢复和真实 HTTP 表单测试 |
| `content/12.4.1` | 运行内容及来源信息 |
| `tools` | 可复现提取工具 |
| `research` | 证据索引和协议规格 |

业务按功能目录扩展，遵循已确认方案中的事务与证据要求。玩法准入条件需记录对应客户端资料、观测行为或明确的自定义配置。

用户要求禁止擅自添加客户端不存在的限制和游戏原本不存在的弹窗报错，包括旧服务端中的各种 `invalid xxx`。如需添加，必须事先询问用户并取得明确同意。开发约定见 [AGENTS.md](AGENTS.md)。

数据库模型修改后，在仓库根目录生成并核对迁移。

```powershell
dotnet ef migrations add <MigrationName> --project src/MFFemulator.Infrastructure
dotnet ef migrations has-pending-model-changes --project src/MFFemulator.Infrastructure
dotnet test
```

提取旧模板的命令如下。原始资料路径属于本地输入，运行服务直接加载已生成的模板。

```powershell
python tools/extract_starter_template.py --source research/private/capture/sessions/20261216_004548_starter_guest_1241/account-state.json --output content/12.4.1/starter-template.json
python tools/extract_startup_responses.py --source F:/Codex/openmff/work/decoded_private/local_guest_state.json --version-response tests/MFFemulator.Tests/Fixtures/official-get-version-current-manifest.json --achievement-response F:/Codex/openmff/work/decoded_private/20260915_120942_20260913_zombiepve/decoded/20260915_120942_20260913_zombiepve_012.json --output content/12.4.1/startup-responses.json --version-evidence E18
```

`gamefiles/`、`research/private/`、运行数据库、构建产物和本地计划文件均已列入 Git 忽略规则。

## 当前接续点

2026-12-15 用户已选定重装后仅完成教程的原版账号作为固定初始存档（E15），自动奖励暂按现状保留。已保存[脱敏观测](research/starter-observation-12.4.1.json)，并于 12 月 16 日完成 E16 登录快照采集和初始模板接入。新的[采集摘要](research/starter-capture-12.4.1.json)保留当前字段基准；原始 Login/Login2、PCAP、密钥及明文保存在忽略目录。原版实机已进入大厅、队伍和物品栏。本地服务A/B/A、重启及背包均已实机验收通过，最新大号E17已导入独立验收库。M2收尾时曾停止服务并恢复官方接入；当前M3设备接入与服务状态按[阶段记录](docs/m3-story-acceptance.md)接续。

以下命令可复现离线对照，不会写入游戏或数据库。报告中的未观测字段不补零，界面占用格数和底层物品条数分别记录。

```powershell
. ./tools/Use-ProjectCache.ps1
python tools/compare_starter.py --source research/starter-observation-12.4.1.json --version 12.4.1
python -m unittest discover -s tests -p "test_*.py"
```

## 完整账号采集

实际抓取与解码流程见[采集工具说明](docs/capture-workflow.md)。工具已迁移到项目内，游客号 9 组请求/响应解码通过，最新大号E17也已采集并接入隔离验收库。登录快照不是全游戏数据或官方身份恢复备份。

## 本地 HTTP 流量统计

Windows 安装 Wireshark 和 Npcap 后，可在另一个 PowerShell 窗口运行以下命令，观察本地测试期间的环回流量。默认使用 PATH 中的 tshark 或 `F:/Software/Wireshark/tshark.exe`，也可用 `--tshark` 指定位置。

```powershell
. ./tools/Use-ProjectCache.ps1
python tools/traffic_summary.py --local --seconds 30
```

实时模式仅统计回环地址 127.0.0.1 上的 TCP 5080。旧 PCAP 或 PCAPNG 可用 `--pcap <文件路径>` 代替实时参数。输出在 `research/private/traffic/`，仅含帧数、字节数、HTTP 计数、重传等统计及来源信息。临时目录在 `.local/`。请求归属和游戏结果要结合本地服务日志判断。脚本不读取账号字段，不生成存档，也不配置模拟器代理。

## 2026-12-12 重装前的本机接入记录

以下记录仅用于追溯。12 月 15 日重装后该配置与转发均已不存在。

本次使用 MuMu 设备 `127.0.0.1:16384`。游戏目录 `/sdcard/Android/data/com.netmarble.mherosgb/files/server_info.txt` 原先缺失，现新增的配置将 `websvr`、`websvr_ssl` 指向 `http://127.0.0.1:18080/NM/`。其余配置沿用 12.2.0 兼容基线。本机配置副本、源哈希及应用哈希保存在忽略目录 `research/private/12.4.1/local-connection.json`，配置内容副本为同目录的 `server_info.txt`。

服务监听 5080，连接转发命令如下。模拟器或 ADB 重启后需重新核对。

```powershell
& F:/Software/MuMuPlayer/nx_main/adb.exe -s 127.0.0.1:16384 reverse tcp:18080 tcp:5080
& F:/Software/MuMuPlayer/nx_main/adb.exe -s 127.0.0.1:16384 reverse --list
```

恢复原接入状态时，先退出游戏，确认该文件仍为本次记录的版本，再删除这一个新增文件并移除对应转发。

```powershell
& F:/Software/MuMuPlayer/nx_main/adb.exe -s 127.0.0.1:16384 shell rm /sdcard/Android/data/com.netmarble.mherosgb/files/server_info.txt
& F:/Software/MuMuPlayer/nx_main/adb.exe -s 127.0.0.1:16384 reverse --remove tcp:18080
```

## 持续验证与后续安排

GitHub Actions执行Windows/Ubuntu的Release构建、.NET、Python、迁移检查及对应PowerShell离线回归；仅使用仓库公开内容，不连接模拟器、不需要个人存档或游戏资源。托管结果以实际运行状态为准，本机干净公开文件导出验证已通过。

下一步先在不改变重试语义的前提下把独立增长的剧情战斗/回执迁出热点JSON，再推进后续剧情和材料成长；公共背包能力随真实调用方提取。详见[审查落实与规划](docs/review-followup-2026-12-16.md)和[状态归属](docs/state-ownership.md)。
