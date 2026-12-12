# MFFemulator

面向《漫威未来之战》12.4.1 的个人本地服务端重建项目。技术栈为 C#、.NET 10 LTS、ASP.NET Core、EF Core 和 SQLite。

## 当前进度

账号管理已实现建号、管理备注、下次登录账号选择、重置前完整数据库备份、事务回滚、账号隔离和持久化游戏会话。管理网页已经通过实际浏览器检查。

协议入口已覆盖 GetVersion、PreLogin、CheckAccount、IamAlive、Login、Login2，以及 SyncData、RenewData、AttendanceInfo、ViewEnhancedHeroRank、GetAchievementList、ChangeNMSCommonLog。账号余额、角色、背包和已归属进度从 SQLite 投影。16 项自动测试覆盖加密 multipart HTTP 请求、账号隔离、服务重启后的投影、重置失效和备份恢复。

12.4.1 客户端已通过本地服务进入可操作主页、队伍和钢铁侠详情。普通剧情、结算、基础成长、背包页面及实机多账号切换仍待完成验收。当前新号模板沿用 12.2.0 教程后资料，未知运营和日历字段保留旧版兼容值，需核对当前版本。账号昵称暂用 `Agent{账号ID}`，公告、邮箱提示和已确认社交身份使用空状态。签到只返回兼容状态，任务列表尚有旧版基线。

启动使用 12.4.0 资源清单，1,029 条记录的名称、大小及 MD5 均与本地 12.4.1 游戏资源匹配。直接请求 `ver=12.4.1` 得到空清单，会触发标题页 `JSON_00000002`。未实现操作通过 HTTP 200 返回加密游戏错误 `err=1`，供客户端进入错误回调。

完整目标见 [重建方案](docs/rebuild-plan.md)，资料来源与缺口见 [证据索引](research/evidence-inventory.md)，协议适配依据见 [协议规格](research/protocol.spec.yaml)。

## 运行

安装 .NET 10 SDK，在仓库根目录运行以下命令。

```powershell
dotnet restore
dotnet tool restore
dotnet build
dotnet test
dotnet run --project src/MFFemulator.Server -- --MFF:DataDirectory=F:/Codex/MFFemulator/runtime
```

打开管理网页 <http://127.0.0.1:5080>。首次启动自动应用数据库迁移。`/health` 返回进程状态和目标版本。

`MFF:DataDirectory` 支持命令行参数或 `MFF__DataDirectory` 环境变量。相对路径按 ASP.NET Core 内容根目录解析。通过上述项目命令启动时，省略该参数会使用 `src/MFFemulator.Server/runtime`。建议采用绝对路径，便于定位账号数据。

数据目录内的 `mff.db` 保存所有账号、选定账号、会话和管理操作记录，`backups/` 保存重置前备份。模板和兼容响应位于 `content/12.4.1`，构建和发布时会复制到输出目录。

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
python tools/extract_starter_template.py --source F:/Codex/openmff/work/decoded_private/local_guest_state.json --output content/12.4.1/starter-template.json
python tools/extract_startup_responses.py --source F:/Codex/openmff/work/decoded_private/local_guest_state.json --version-response tests/MFFemulator.Tests/Fixtures/official-get-version-manifest.json --achievement-response F:/Codex/openmff/work/decoded_private/20260915_120942_20260913_zombiepve/decoded/20260915_120942_20260913_zombiepve_012.json --output content/12.4.1/startup-responses.json
```

`gamefiles/`、`research/private/`、运行数据库、构建产物和本地计划文件均已列入 Git 忽略规则。

## 暂停与接续

本轮于 2026-12-12 按用户要求暂停，开发服务已停止。MuMu 中的本地接入配置及测试数据库保留。接续启动服务后核对 ADB reverse，再进行实机账号 A/B 切换、重登和重启检查，随后推进 GetStoryInfo、StartStory、FinishStory 及有证据支持的基础成长。完整待验证事项见证据索引。

## 本机客户端接入记录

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
