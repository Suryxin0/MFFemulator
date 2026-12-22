# MFFemulator

## 当前进度

本轮同步 Phase 52–56 和巨型首领单人房。MuMu 原版 12.4.1 已验证 C# 单人房建房、开战、胜利结算和五轮奖励入账。各阶段的自动结果与剩余实机项目见 [原版集中验收清单](docs/original-client-acceptance.md)。

Phase 52 已接入高阶英雄自选、刀剑选择器、更多邮件及背包奖励、商城英雄补给与累计保底、接力、四种期限商品，以及徽章碎片制作和类型材料转换。交付覆盖、剩余缺口和 Phase49–52 合并实机清单见 [Phase 52 商城、道具与英雄发放](docs/phase52-commerce-rewards.md)。

Phase 53 接入日常与周常、成就、签到、答题、成长向导、学院阶段奖和有同版证据的通行证赛季。模块范围与自动结果见 [Phase 53 任务与长期运营](docs/phase53-tasks-and-passes.md)。原版验收统一维护在 [原版集中验收清单](docs/original-client-acceptance.md)。

Phase 54 接入巨型首领大厅与预设、世界活动时段，以及更多常驻挑战的结算和任务联动。巨型首领单人房由内置 C# 服务托管，启动和验收见[单人房间联测与结算](docs/giant-boss-solo.md)。[Phase 54 挑战与特殊战斗](docs/phase54-challenges-and-special-battles.md)

Phase 55 接入彼界与团队战自动连战、时间线助威与增益已有状态，以及联盟占领战的真实驻防、预设和奖。[Phase 55 对战与联盟](docs/phase55-pvp-and-alliance.md)

Phase 56 接入原版有据活动的任务、发奖与限时兑换，覆盖活动标志、世界首领任务和英雄追击战任务。[Phase 56 活动系统](docs/phase56-timed-activities.md)

Phase50 的 5092 隔离版已接游戏商城上下架、组合包发货、概率配置和 GM 邮件批量发放。主动使用的补给、选择器、组合包及待补路径见 [Phase50 游戏商城与道具](docs/phase50-shop-items-config.md)。

Phase51 重建 12 月 16 日 E17 大号验收档，补齐制服、VIP 等有证据的进度。GM 提供分页物品工作台和七类装备定制邮件。启动方式见[本地服操作手册](docs/local-server-operation.md)，存档和自动验证情况见 [Phase51 交接](docs/phase51-e17-gm-equipment.md)。

Phase49 当前使用 12 月 16 日的 E17 大号做隔离验收。已补回主题任务和向导状态，后台样式已恢复并获用户确认。当前服务、存档恢复点和原版待验项目见 [E17 验收交接](docs/phase49-main-account-repair.md)。


Phase46 接入时间线、彼界与团队战竞技场的本地对局、联盟周榜和占领战，以及神盾局自然经验、好友合作点与实际成长排行。[已实现范围、测试与待补分支](docs/handoff-2026-12-20-phase46.md)

Phase41–43 覆盖玩家资料及神盾局等级、好友和排名、联盟及联盟战斗、神盾局存档。 [开发接续](docs/handoff-2026-12-20-phase41-43.md) · [原版集中验收](docs/phase41-43-acceptance.md)

Phase39 接入五项常驻挑战，暗夜比邻星碎片招募已通过原版实机复测。用户将五项挑战的剩余实机安排到后续和其他功能一并验收。Phase40 补齐了一批队伍与英雄操作，原版集中验收清单已记录。[挑战五项](docs/phase39-challenge.md) · [队伍与英雄](docs/phase40-heroes-teams.md) · [接续交接](docs/handoff-2026-12-20-phase40.md)

## Phase38 存档、资源与道具整改已验收

2026-12-20，用户在 MuMu 原版 12.4.1 客户端确认助燃点显示和战斗扣费、次元刷新后的奇异博士任务即时进度、派遣多英雄提交、无隐藏券十连扫荡均已修复。[复测记录](docs/phase38-retest.md)

已接整次升级恢复点、同目录写保护、体力恢复、剧情补给和旧箱修复、四类进阶精通券、两种充能物品。道具管理页可检索和导出 47,747 条定义，查看实际发放方式、来源、用途及证据。覆盖示例只改变剧情首通 3★神器补给。代码目录、GM 操作、配置恢复、审查 01–32 的结论及集中实机步骤见 [Phase38 整改记录](docs/phase38-review.md)。本地 Release 构建和 299 项 .NET 测试通过。测试使用独立副本，正式存档未动。[下一轮候选方向](docs/next-development-roadmap-2026-12-16.md)

## Phase37：战争五项

Phase37 已收尾。战争五项接入派遣挂机和商店、次元隐藏券与日常掉落、剧情拼图与单账号隐藏剧情、主题豪华权益，以及传奇挑战扫荡与额外奖励。原版手机已确认次元普通扫荡及主题、传奇反馈修订，MuMu 已确认派遣箱邮件、妖精皇后省电背景、两种剧情补给及传奇旧档额外奖补领。新购买的传奇额外奖励包可在取货时一并领取已通关篇章的奖励。验收范围和后续待补项目见 [Phase37 战争五项](docs/phase37-war.md)。

## Phase36 商城和养成兑换

已接主商城目录、常规货币与代币购买、支援和其他世界兑换、徽章单抽／十连、部分随机与自选奖励、一批背包礼包和随机箱开封。原现金商品在客户端商城用本地积分结算，单品直接到账，组合包通过邮箱确认领取。普通水晶基础量累计 VIP，普通里程跨档自动发邮箱，首购奖励从客户端领取。v6 修复已通过实机。当前覆盖范围、实机记录和剩余功能见阶段页。[Phase36 商城和养成兑换](docs/phase36-shop.md)

## Phase35：协作收藏和制作

协作收藏支持教程、成就领奖、词条切换和强化，制作支持机器升级、单次与批量配方、限次和邮箱自选奖励。用户已在 12.4.1 独立档完成联合实机，反馈未发现问题。二阶英雄自选按普通升二阶基线发放，已有词条保留，缺失段按装备等级补齐。[Phase35 实现与验收](docs/phase35-squad-crafting.md)

### Phase34 邮箱和特工

邮箱支持单领、批领、自选和随机结果邮件，兼容已有徽章待选和回执。特工支持材料强化、分配和重置点数，以及本地账号等级榜。用户已完成独立档实机验收，反馈未发现问题。[Phase34 实现与验收](docs/phase34-mailbox-agent.md)

### Phase33 刀剑、徽章和 J.A.R.V.I.S.

刀剑已接入附魔、装卸、转换、重洗及库存操作。徽章支持成长、收藏与支援奖励，J.A.R.V.I.S. 支持芯片成长、数据片和三槽预设。用户在独立档确认刀剑改属性、混合出售及 J.A.R.V.I.S. 入口已修复，徽章加成正常显示。自然产出和战斗内效果随对应玩法接入。[Phase33 实现与验收](docs/phase33-account-progression.md)

### Phase31 漫画卡

已接入卡组、用途绑定、背包、图鉴、普通／快速／批量合成、品质变换、六段精工、锁词条重洗及二次精工券。独立档实机反馈未发现问题。精工任务和年度收藏标志随战斗和活动玩法补齐。见 [Phase31 实现与验收](docs/phase31-comic-card.md)。

### Phase30 特殊装备／C.T.P.

已接入两槽装卸、第二槽开放、用途预设、背包操作、方尖塔强化与洗炼、C.T.P. 精炼／再炼和交换券。精炼入口和换券后 C.T.P. 名称、图标已通过实机复测。背包券余量即时显示仍有滞后，已核对回执和保存结果。制作暂缓。见[Phase30 范围与验收](docs/phase30-special-equipment.md)。

### Phase29 神器

神器穿戴、替换、卸下，背包及装备位的强化与变更属性，以及锁定、出售、分解和转换已接入。用户实机验收未发现问题，并确认保留部分强化进度的私服规则。见 [Phase29 验收说明](docs/phase29-artifact.md)。特殊装备候选及原始边界见[预研记录](docs/special-equipment-stage-preparation.md)。

### Phase28 乌鲁与奥丁（已发布）

乌鲁／奥丁的装卸、增幅和增幅券、三种合成、库存及装备位觉醒、锁定和出售已接入，用户已完成独立档实机验收，未发现问题。当前版规则与用户批准的旧版权重分开保存，详见[Phase28 验收说明](docs/phase28-uru.md)。

### Phase27 制服（已发布）

制服穿脱、标准购买、经验、升品、升品券和词条已接入。限定及季节商品保留 12.4.1 快照的原币种和销售窗口，不改成水晶直购。用户确认已测制服操作通过；验收记录和数据边界见[Phase27 制服](docs/phase27-uniform.md)。

### Phase26 英雄本体养成

英雄本体批次已完成联合实机验收：三阶段潜力券、觉醒技能与超越、升阶券、已持有原生高阶英雄成长、普通装备及英雄类型。水晶连续强化的专项复测已通过；隔离档实测美国队长第一件装备从 +17 连续升到 +20。全量 195 项 .NET 测试通过，无待应用的模型变更。见[本批范围与实机记录](docs/phase26-hero-closure.md)。

世界首领探索点、自然招募／领券、T4 活动折扣和派遣不计入该阶段验收。

### Phase25 验收回顾

浩克普通 T3→T4 已在测试账号 2 实机通过；ISO‑8 套装页、人气榜和六星强化材料混合觉醒已获用户专项复测通过。ISO‑8 库存的锁定/解锁、出售和分解也已实机通过；自然获取另排。实际扣费与产物见[库存验收](docs/phase25-iso8-module-closure.md)。本阶段当时只重建了制服规则表，后续事务已由 Phase27 接入。见[本批修复、养成范围与验收](docs/phase25-growth-2026-12-17.md)。

### Phase23/24 实机验收（已完成）

当前优先修复已接入养成，不继续扩展派遣。12.4.1材料型高级技能事务、RenewData材料页签修复及当前英雄/制服升阶动画本地CDN接入已完成；用户已确认材料技能、宇宙种子页签和升阶演出集中实机通过。升阶是当前英雄/制服的模型动画，不是视频。143项.NET与33项Python通过；其他未实现运营/玩法和完全断网仍按各自阶段记录。详见[本批完整状态与交接](docs/phase24-growth-fixes-2026-12-17.md)及[隔离工具](docs/development-scenarios.md)。

**以下Phase19/22的测试计数与暂停安排保留为历史记录，不覆盖上述最新状态。**

最新优先级：英雄养成及真实解锁前置。装备/类型之后，已接入三段潜力开发与强化、潜力等级提升及普通T2/T3晋升；全量119项.NET、26项Python通过，原客户端新增模块实机仍待验收。用户已确认下一步优先真实派遣至4-2，不伪造通关/探索点。见[Phase19高阶养成交接](docs/phase19-higher-growth.md)及[Phase18装备/类型](docs/phase18-hero-development.md)。以下旧计数和顺序按历史时点阅读。

最新进展（Phase22）：已采纳审查建议，新增[隔离养成验收工具](docs/development-scenarios.md)，并修复代表英雄引用、强化内部库存契约及新增兼容迁移。当前137项.NET、26项Python通过；新工具PowerShell 7/5.1各6项离线检查通过。新功能原客户端验收仍待进行，派遣不自动恢复。见[阶段结果与待核对边界](docs/phase22-review-improvements.md)。

当前暂停说明：用户因潜力开发券尚未接入，暂不安排这轮实机验收；后续开发等待用户重新确定计划。既有派遣优先决定保留为历史方向，不自动继续实施。

2026-12-16对话删除后的最新接续见[恢复审查报告](docs/project-review-2026-12-16-recovery.md)。开发成果与存档仍在；999修复后用户已反馈当前测试没有问题，已测范围登记通过，不重复安排同一轮测试。此前交接中的数据库数量与运行状态为检查当时快照。

面向《漫威未来之战》12.4.1 的私服项目，首期供个人本机游玩。目标是让原版客户端连接自建服务端，实际运行玩法并独立保存账号和进度。技术栈为 C#、.NET 10 LTS、ASP.NET Core、EF Core 和 SQLite。

## 当前进度

早期时间/资源循环和真实派遣暂缓，当前已收口英雄本体养成，后续养成模块顺序待确认；历史范围见[后续开发路线](docs/next-development-roadmap-2026-12-16.md)。

最新反馈修复：999是无上限哨兵，已修正GM与剧情共用增量堆叠逻辑，41项相关回归通过；历史多堆保留ISN，不自动合并原存档。后台刷新只分析、暂不实现，见[堆叠修复与刷新说明](docs/stack-semantics-2026-12-16.md)。


Phase13已批量实现第二章与普通原生T1角色基础成长：召唤、战斗经验/等级、经验芯片、普通技能、星级升阶、精通、初级自动装备及独立成长回执。实机反馈的单技能连续跨级故障已修复并通过自动测试。Phase14已增加12.4.1物品目录和基础GM网页：按名称/ID/类别检索、按账号查看背包与货币、调整普通堆叠物及余额；写入复用账号事务和库存账本。当前69项.NET、17项Python内容/离线、5项采集测试通过，公开文件独立导出构建/69项.NET也通过；Release构建0警告/错误，EF模型一致，PowerShell 7和5.1的5项启动器检查均通过。用户已进行部分实机并启动过存档迁移；只读核对现验收库存有12场剧情、12条开始索引、2条成长回执，后续直接续用，不清空或重置。用户现已反馈本轮测试没有问题，已测范围登记通过，未逐项列举的专项不扩大认定；本轮无新远端CI结果。

新号模板在原E16八项进度基础上补存同一源资料的ARO为第九项，已有账号保存值不覆盖；新导入按各自来源保存ARO。下文50项及“下一阶段”是Phase12交接基线，当前新增玩法及明确缺口以Phase13记录为准，已通过的M2/第一章实机仍保留。

### Phase12交接基线（历史）

账号管理已实现建号、管理备注、下次登录账号选择、重置前完整数据库备份、事务回滚、账号隔离和持久化游戏会话。管理网页已经通过实际浏览器检查。

协议入口已覆盖 GetStoryInfo、StartStory、FinishStory、ChangeDeck、EnhanceSkill，以及 GetVersion、PreLogin、CheckAccount、IamAlive、Login、Login2 和 SyncData、RenewData、AttendanceInfo、ViewEnhancedHeroRank、GetAchievementList、ChangeNMSCommonLog。账号余额、角色、背包和已归属进度从 SQLite 投影。50 项 .NET 测试覆盖加密 multipart HTTP 请求、账号隔离、服务重启后的投影、重置失效、旧剧情存档升级、备份恢复和新号可见状态。另有 12 项 Python 离线及内容测试和 5 项抓取工具测试。

剧情战斗及回执已迁入独立表，登录不再加载全部战斗历史；下次启动自动备份并转换旧存档，所有历史回执保留。真实验收库副本核对通过，热点剧情JSON从60,507字节降至709字节，原运行库尚未升级。使用与恢复见[剧情存储升级](docs/story-storage-migration.md)。此阶段未增加新章节或材料成长，下一阶段集中实机验收。

12.4.1 客户端已通过本地服务进入可操作主页、队伍和钢铁侠详情。A/B/A切换、背包、重登和服务重启已通过用户实机验收；普通剧情1-1开战、结算、队伍保存、首通奖励唯一性及重登/服务重启后的关卡解锁已通过用户实机验收；普通第一章三关、队伍保存、首通奖励和基础普通技能升级，以及重登/服务重启持久化均已通过用户实机验收，见[成长验收记录](docs/m3-growth-acceptance.md)。M3最小可玩切片完成，后续章节、材料技能、任务与时间周期尚未完成。当前新号模板来自 E16：用户指定游客号的 12.4.1 实际 Login/Login2，含六名角色、两条背包记录和八项进度。其他运营响应仍有旧版兼容值，日历语义需继续核对。账号昵称暂用 `Agent{账号ID}`，公告、邮箱提示和已确认社交身份使用空状态。签到只返回兼容状态，任务列表尚有旧版基线。

启动使用E18当前12.4.0资源清单，1,029条记录的名称、大小及MD5均与设备实际12.4.1资源匹配。旧E13清单有8项过时，曾导致19.79MB更新提示，现已修复。直接请求 `ver=12.4.1` 得到空清单，会触发标题页 `JSON_00000002`。未实现操作通过 HTTP 200 返回加密游戏错误 `err=1`，供客户端进入错误回调。

完整目标见 [重建方案](docs/rebuild-plan.md)，资料来源与缺口见 [证据索引](research/evidence-inventory.md)，协议适配依据见 [协议规格](research/protocol.spec.yaml)。

2026-12-16 已完成工作区审查和独立复验，详见[项目审查报告](docs/project-review-2026-12-16.md)。随后已完成M2主验收和当前大号采集，详见[本轮交接](docs/session-2026-12-16.md)。第一章及基础成长已通过，见[M3验收记录](docs/m3-story-acceptance.md)；本轮已核对[开发审查建议](docs/review-followup-2026-12-16.md)，新增公开文件CI及迁移一致性检查，修复排名响应英雄组固定值；重复请求因果与评分计算仍待核实。

## 运行

日常开启或关闭测试服、切换官服及恢复 MuMu 转发，见 [本地服操作手册](docs/local-server-operation.md)。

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

重置保留账号标识及管理备注，从当前模板重建目标账号状态，递增账号代次并使该账号的既有会话失效。账号管理、玩法写操作、GM写操作和重置备份共用单进程账号变更协调锁；游戏会话写入在同一数据库事务校验账号代次。

新增开发测试页 `/Items` 可按12.4.1物品名称、ID和类别查目录，查看测试账号背包与余额，并调整普通堆叠物品和已有货币字段。写操作复用账号事务锁、库存账本和管理事件，不直接操作数据库或创建第二份背包。静态内容来源及持久化边界见[静态内容目录](docs/static-content-catalog.md)，能力范围和重建命令见[GM后台说明](docs/phase14-gm.md)。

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

本轮保留已验证成果、现有测试进度及待实机项目。下一轮范围由用户在新对话确定。[当前交接](docs/handoff-2026-12-20-phase40.md)

### 初始存档及早期接入（历史）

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

GitHub Actions 在 Windows 上验证 Release 构建、核心协议与 GM 的 .NET 测试、Python、EF 迁移一致性和 PowerShell 离线回归。需要全量 .NET 回归时，从 Actions 的 **Public regression** 页面选择目标分支，点击 **Run workflow**。托管检查使用仓库公开内容，原版游戏实机验收单独记录。

此前讨论的开发顺序、下一轮待确认事项及各功能的状态归属见 [开发路线](docs/next-development-roadmap-2026-12-16.md) 和 [状态归属](docs/state-ownership.md)。
