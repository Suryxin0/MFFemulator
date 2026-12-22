# 资料与验证索引

## Phase39 挑战五项

- 当前版 text 包和产物摘要、覆盖计数、旧项目对比及各模块未决边界见 [Phase39 挑战五项](../docs/phase39-challenge.md)。单模块详细核查记录放在 `.local/phase39/`。
- `SceneShadowlandReady.UpdateStageInfo`、`SHADOWLAND_QUEST_TEXT`、`SHADOWLAND_QUEST_REWARD_PICK` 共同确认普通层额外奖要求至少三名 6★英雄。客户端结算从 `qr` 及 `attachedItemList` 对应同一结果。90500 的 110 项按用户确认等权，一键扫荡使用原来的上周阵容与当前星级逐层结算。
- `StoryHiddenOpenDungeonInfo.get_IsAbleEnter` 与达成检验分开。客户端逐局自动递增次数，开战发送扫荡券序列和次数，结算应用 `clearTicketsLeft`。实际首局、第二局扣券纳入 [集中验收单](../docs/phase39-acceptance.md)。
- 丧尸榜详情分别显示历史与当季成绩，角色卡用具体形态、`grade` 和 `aLv`，旧登录与榜单代表头像一致。大厅最高难度跨周保留使用已确认本地规则。两种成长分的分值由服务端下发，原公式无直接证据，经用户同意采用本地计算。世界首领其他常驻难度的材料和经验沿已批准比例，六档以传奇 5 场旧实测一致的公式计算征服分。其余五档的公式标为本地规则。
- 世界首领传统活动入口使用事件类型 25，活动任务界面使用 60，原版个人隐藏裂缝列表刷新路径待证。收藏日期解析确认新阿斯加德旧活动已过期。本期已从运行路径撤出活动草稿，同一来源的常驻收藏继续接入。[留档](../docs/phase39-local-rules.md)

## Phase38 本地核查与实机验收，2026-12-20

- 用户确认修复版四项实机通过，日志和隔离档回执核对结果见 [复测记录](../docs/phase38-retest.md)。本轮不从人工起点推定自然获得。

- 首轮 MuMu 反馈证据位于 .local/phase38/phase38-mumu.log 与隔离库。客户端 WWWUtil.ParseDefault 读取 ugi.gbp、gbplrt 与 eqInfo。TimerManager.UpdateChargeTimer 以 TimerData.ElapseInterval推进。DispatchContentsSystem.GetDispatchHeroList 生成槽号和组号列表，PacketTransfer.DispatchHeroes 对列表做 Base64 编码。只留字段和结论。
- 同版 GAME_CONFIG、BURNING_POINT、STAGE 与 Burning.GetDiscountEnergyRate、StageData.requireTicketCount、FarmingStageClearTicketUsePopup 相符。普通助燃点 40%，超过 100 时 50%，有效对应权益走另一组配置。低于一局消耗时按原价，不扣零头。详见 [Phase38](../docs/phase38-review.md)。

- 12.4.1 text 的 GAME_CONFIG.ENERGY_COOLTIME=300。131 份完整同版字段样本均超上限，9 次变化均更新至当前时间加 300 秒。离线恢复与旧档起算是已批准的本地规则。剧情 3★神器补给 13515 的 13 候选来自 warCandidates，公示缺失，采用用户批准的本地等概率。
- 旧项目 server/app/hero_ticket_protocol.py、hero_ticket_transaction.py、progress.md 对照同版物品说明和选择逻辑。12.4.1 SelectEvoluteAwakeHeroPopup.Show、MyData.GetHeroesWithAwaken 和 MyInventory.GetAvailableAwakeningItems 的筛选委托均确认星级筛选在客户端。旧服额外拒绝不移植。类型 308 至 311 共 20 条，详见 [阶段记录](../docs/phase38-review.md)。同版 UseItemConsumable、UseItemOk 与 9911 能量补给和 9921 助燃点补给的面值、资源映射相符。
- 私有依据维持在本地原位置。临时分析在 .local/phase38/ticket-ui.txt、.local/phase36-consumable-native.txt。隔离演练与默认索引在 .local/phase38。开发用初始快照仅只读汇总，不包含账号明细。

更新于 2026-12-16，目标客户端 12.4.1。以下本地路径用于追溯资料，服务运行使用项目内的内容文件。

历史审查与M2交接均为对应时点记录。当前已由用户确认普通第一章、队伍、首通唯一性、基础普通技能及重登/服务重启持久化验收通过，M3最小可玩切片完成，见[成长验收结果](../docs/m3-growth-acceptance.md)。本轮审查跟进新增CI、模型回归和排名响应hgi修复；本机公开文件独立验证为.NET36、Python12+5、双PS宿主各5项、EF模型检查及Release构建通过。托管CI和排名修复后实机效果分别记录；不能沿用M2收尾文字假定当前设备/服务已停止。

## E17/E18/E19 M2验收结果（历史时点）

- E17最新大号会话 `20261216_010303_main_account_1241`，9组请求/响应全部解码，278名角色、1367条物品。私有账号快照SHA-256为 `e4a6a9c5cdb0e86322fc47a91f3d9068433c7f02e11a8fc1dc727922ab11d0d7`；目录 `research/private/capture/sessions/20261216_010303_main_account_1241/`。
- E18当前公开清单样例 `tests/MFFemulator.Tests/Fixtures/official-get-version-current-manifest.json`。请求platform=0&ver=12.4.0，响应94368字节，SHA-256为 `bb07bbf5cbf6e782c507bbbd988bb345279ec173704508cb9455bf579e3864e4`。1029项名称、大小、MD5全匹配设备。旧E13的8项过时，正好对应19.79MiB误更新；当前清单修复已实机验证。
- E19用户确认A大厅/队伍/物品栏、B大号状态/队伍/物品栏、切回A及原生服务重启后均正常。两号各20项字段的加密HTTP对照通过，7个旧会话重启后心跳通过。隔离库 `runtime/m2-20261216`，正式库未改。
- 证据：`research/private/capture/verification/m2-imported-accounts.json`、`m2-restart-result.json`、`research/private/12.4.1/20261216-m2-local-connection/` 和隔离库服务日志。客户端结论由本对话用户明确反馈，未用自动化自环代替。
- 旧E12接入配置和后续E15检查保留作历史；当前已恢复官方接入，不能按旧文档假设仍连接本地服务。

## E16 当前版游客号登录快照（2026-12-16）

用户协作确认原实例游客号重登进入大厅，采集会话 `20261216_004548_starter_guest_1241`。9 组游戏 HTTP 请求与响应全部解码，取得同一会话的 Login/Login2。原始账号状态在 `research/private/capture/sessions/20261216_004548_starter_guest_1241/account-state.json`，SHA-256 为 `391f0abb3dc492552ea81a86b7b360d9ae041e790c1b97b47419c18e50c9e30b`；PCAP 的 SHA-256 为 `caeb6426babd29c8d1ba469fb2a82510ba407d57c59a5e919addd3e9507e5d01`。

[脱敏采集摘要](starter-capture-12.4.1.json)与原 E15 观测分开保存。当前6项资源、6名角色、教程和阵容与原观测一致；完整Login背包只有扫荡券200、新特工名称变更券1。旧 E03 的1000022/type100×100不存在于当前响应，现按实际完整数据替换。角色装备及时间字段也来自当前源，不仅是删除旧物品。

运行模板已更新为 `post-tutorial-12.4.1-guest-v1`，含6项余额、6名角色、2项物品及8个进度片段，物品实例号使用账号范围本地序号。20项对照全部匹配，.NET建号/重登/重置回归通过。既有数据库未自动覆盖。其余运营响应、任务和邮箱模块仍有旧版兼容基线，不把登录快照称为全游戏完整导出；新模板本地客户端验收已在E19通过。

设备Root和完整采集链路已实测；ready/stop后NAT、reverse、CA overlay、代理、抓包均清理。工具文档见[采集流程](../docs/capture-workflow.md)。用户明确不需要保留官方游客身份，额外创建的1号副本已删除，后续在原0号采集大号。

## 重装后核对

E15 为 12 月 15 日的 MuMu 0 观测和用户确认。设备上版本为 12.4.1 / 280093，资源目录 1,029 项。用户已完成或跳过开场教程，进入大厅后未手动领奖。该设备启动游戏自动登录。早期 E12 的本地配置已随重装消失，检查时没有 server_info.txt 或 reverse。用户新号与 runtime 数据库中的本地账号是两个独立来源。

原始截图和摘要清单保存在忽略目录 `research/private/12.4.1/2026-12-15-relogin/`。首次复测遇到网络连接错误。用户调整 TUN 协议栈及严格路由后，23:18 启动并自动进入原版大厅。无法单独归因。旧项目 E03、E14 已重新核对哈希并重复生成两份内容文件，和当前工作区逐字节一致。

### E15 固定初始存档基准

用户已指定这个账号为固定基准。下表为 12.4.1 原版客户端的可见状态，未读取登录凭据、账号私密字段或完整存档。与 E12 本地服务验收分开记录。[脱敏观测](starter-observation-12.4.1.json)可通过 `tools/compare_starter.py` 离线核对。

| 截图编号 | 实测结果 | 仍需核对 |
| --- | --- | --- |
| 11、19、30 | 能量 340/40，金币 0，水晶 0，火焰图标 100。顶部等级 1，另有 Lv.4。关闭签到提示后余额未变 | 水晶分项、其他图标及等级的内部字段 |
| 12–16 | 新增 7 天、28 天、8 周、每月签到分别提示水晶 100、六星英雄补给、能量 100、英雄碎片选择器 40 已发至邮箱。特别签到显示 2/28，26、27 已勾选 | 未进邮箱。不能把已发邮件当成余额或教程固定赠送。签到计数不可当成建号当天的值 |
| 16、17 | 北京时间 23:20 显示签到更新、下次浇水还剩 23 小时 39 分 | 这两项的下一次刷新约在北京时间 23:00，其他日切和周切未确定 |
| 20 | 队伍 1 左美国队长、中钢铁侠、右黑寡妇。可见六名已拥有角色，均为 60 级、六星、II | 经验、技能、装备及其他未显示字段 |
| 22–25、28、29 | 扫荡券 200，新特工名称变更券可见。占用 2/750，消耗品 2，容量说明中其余分类为 0 | E03 另有 1000022 × 100，旧表类型 100 为 MaterialHeroMap。物品栏占用未证明底层记录数，不据此删项 |

E03 物品对照来源为旧项目 `server/runtime/item_catalog.json`、`docs/ITEMS/types.zh-CN.md` 和 `docs/ITEMS/active-300-316.zh-CN.md`。对照仅使用 2001、8002 的名称和类型映射。旧规则与限制未引入。

### M2 测试账号与抓包工具

2026-12-15 用户指定 B 使用最新大号数据。旧项目 9 月样本只用于验证文件兼容性，不导入测试账号。旧 `server/scripts/official-capture.ps1` 依赖设备端抓包和旧 Python、代理环境，重装后路径与依赖不匹配。仅沿用分次归档和统计思路。

Windows 的 Wireshark 5.0.0 和 Npcap 已实测。新工具 `tools/traffic_summary.py` 读取历史样本得到 364 帧、9 个 HTTP 请求和 9 个二进制响应。另用本机合成请求验证环回模式，发出和记录的请求各 1 条。结果只证明统计工具可用。尚未取得最新大号的账号数据，也未执行实机 A/B 切换。

## 已复用与待迁移的资料

| 编号 | 来源 | 当前结论与范围 |
| --- | --- | --- |
| E01 | `F:/Codex/openmff/server/app/mff_protocol.py` | 12.2.0 HTTP、帧、AES-CBC、Snappy 的旧实现依据，当前版本兼容性待核对 |
| E02 | `F:/Codex/openmff/work/post_tutorial_template_contract.md` | 新号资料的身份、会话、社交、时间与玩法状态归属审计，可复用字段清点方法 |
| E03 | `F:/Codex/openmff/work/decoded_private/local_guest_state.json` | 12.2.0 教程后候选状态，已抽取六个角色、三条背包记录、六项资源与部分进度，源文件 SHA-256 随模板保存 |
| E04 | `gamefiles/12.4.1/apk/split_config.arm64_v8a/lib/arm64-v8a/libil2cpp.so` | 当前 ARM64 代码库，89,516,584 字节，SHA-256 `2dd1a17eb152109f774f295612ce66f6c6d332eac09bb6e88c99a116c6b08833` |
| E05 | `gamefiles/12.4.1/com.netmarble.mherosgb/files/il2cpp/Metadata/global-metadata.dat` | 当前元数据，20,845,724 字节，SHA-256 `6c6d99329cc49ce18f86826b714871f22337890f77f8e7aef8c9180773cef323`，与 APK 内嵌副本一致 |
| E06 | `research/private/12.4.1/il2cpp/` | E04/E05 经旧项目已有 Il2CppDumper 导出的类型、签名、RVA 与字符串索引，方法体语义需另外分析 |
| E07 | 本机 MuMu 设备只读检查 | 包 `com.netmarble.mherosgb`，版本 12.4.1 / versionCode 280093，Android 15，设备 ABI x86_64，ARM64 游戏使用转译 |
| E08 | `F:/Codex/openmff/server/runtime/` 与 `server/app/` | 已有内容表、玩法逻辑与测试场景。逐功能核对 12.4.1 差异和旧限制依据后迁移 |
| E09 | `research/private/12.4.1/login-bounded-assembly.txt` | 当前 ARM64 方法区间核对，确认封装、会话派生、密钥选择、Snappy/纯 JSON 回退与登录读取入口 |
| E10 | `research/private/12.4.1/java-bootstrap-evidence.txt` | 当前 DEX 的 getAesKey 指令与旧版启动材料一致 |
| E11 | `tests/MFFemulator.Tests/Fixtures/official-get-version.json` | 12.4.1 公共 GetVersion 无账号请求的真实响应，独立于本地编码器的解码验证依据 |
| E12 | `research/private/12.4.1/local-connection.json`、`runtime/server-out.log` 及 MuMu 实机观测 | 新增 server_info.txt 与 ADB reverse 后，12.4.1 完成登录、主页、队伍和钢铁侠详情。账号 1 的操作日志与界面推进相互对应 |
| E13 | `tests/MFFemulator.Tests/Fixtures/official-get-version-manifest.json`、`research/private/12.4.1/manifest-comparison.json` | 资源请求版本 12.4.0 返回 1,029 条清单，名称、大小和 MD5 全部匹配本地 12.4.1 资源；修复空清单触发的标题页错误 |
| E14 | `F:/Codex/openmff/work/decoded_private/20260915_120942_20260913_zombiepve/decoded/20260915_120942_20260913_zombiepve_012.json` | GetAchievementList 字段形状依据，SHA-256 `d54589bf584d36165d2483685f160862bb05814f569575d61a4be0b5c4a035f3`。值来自 E03 新号 Login，资源来自数据库，任务完整语义仍待核对 |

Il2CppDumper 在初始化阶段提示文件可能受保护，随后找到注册信息并完成导出。导出结果可用于定位分析入口。

## 当前版本的分析入口

以下 RVA 属于 E04 对应文件。`dump.cs` 行号采用本次导出文本的物理行号，可通过方法名重新定位。

| 类型与方法 | RVA | dump.cs 行号 | 后续核对内容 |
| --- | --- | --- | --- |
| `PacketTransfer.GetVersion` | `0x218ED10` | 157057 | 版本请求、响应和启动顺序 |
| `PacketTransfer.PreLogin` | `0x218F85C` | 157084 | 登录请求字段 |
| `PacketTransfer.PreLoginOK` | `0x21901C0` | 157087 | 身份、会话与密钥赋值 |
| `PacketTransfer.Login` | `0x21911B4` | 157108 | 主登录参数与返回状态 |
| `PacketTransfer.Login2` | `0x2191874` | 157117 | 后续主页数据 |
| `PacketTransfer.StartStage` | `0x21931E4` | 157165 | 初期剧情关卡入口 |
| `StagePlayInfo.OnDayChanged` | `0x1FB50F0` | 119971 | 周期状态语义 |
| `StagePlayInfo.LoadJson` | `0x1FB59D0` | 119998 | `stagePlayInfo` 字段解释 |
| `WWWUtil.MakeHeader` | `0x1758A60` | 390074 | 请求头长度与会话编码 |
| `WWWUtil.GetRountine_internal` | `0x1759C24` | 389984 | 请求流程，需继续查看迭代器 `MoveNext` |
| `WWWUtil.OnRequestFinished` | `0x175A114` | 389993 | 响应解密、解压与派发 |
| `WWWUtil.UsePacketKeyFirst` | `0x175A834` | 按方法名定位 | 不同操作的密钥选择 |
| `CryptUtil.get_packetKey` / `set_packetKey` | `0x173C7DC` / `0x173C804` | 385765 / 385768 | 会话密钥生命周期 |

## 新号模板的剩余工作

当前模板已按E16更新，包含六项资源、六个角色、两条背包记录和八个进度片段。Login/Login2 已从账号状态投影 `accountInfo`、`ugi`、英雄、背包、阵容、教程、剧情进度和卡组片段。12.4.1 实机已显示主页资源、六名角色与钢铁侠详情。其余模块暂用标明来源的 12.2.0 兼容响应，背包页面和后续业务语义仍待验证。

- 源资料标识为教程已完成。六个角色均为 60 级，体力 `ge=340`、容量 `gmaxE=40`。这些值作为观测事实保留，12.4.1 初始奖励与角色状态仍待核对。
- `characters[].detailsJson.bcts=1788534000` 和 `stagePlayInfo.nwrt=1789088400` 是保留的捕获值。字段语义及初始化方式需进一步确认。数据库创建时间使用当前 UTC 时间，游戏领域的这些字段尚待专门处理。
- 已抽取教程记录为 `[1,161,166,167,183,168,169,170,171]`，`introTutorialSkip=2`，`afterTutorialBranch=1`。需以当前客户端确认后续解锁与奖励状态。
- 抽取工具显式选择玩法数据，并保存源版本、目标版本、源哈希和待验证标记。账号身份与内部会话由本地系统创建。
- 六个初始角色已达到 60 级，第一条可玩验收中的基础成长操作需要结合当前初始状态选定，例如资料支持的技能或装备成长。
- 已确认的个人资料及资源时间锚点在建号和重置时初始化。昵称暂用 Base64 编码的 `Agent{账号ID}`，与 PreLogin 一致。已确认的社交身份、论坛身份、公告和邮件提示清空，其他旧运营日历值仍待逐项核对。
- 早期账号缺少新增进度片段时，读取使用账号创建时间补默认片段。该兼容路径保留已保存的余额、角色、物品和进度。

## 已验证的工程范围

| 功能 | 服务端实现 | 自动验证 | 客户端验收 |
| --- | --- | --- | --- |
| 账号网页、建号、备注、选择 | 已实现 | HTTP 表单测试通过 | 管理网页建号通过，游戏A/B/A切换已通过E19 |
| SQLite 模式迁移与持久化 | 已实现 | 新库、迁移、重开及模型检查通过 | 服务重启后游戏状态已通过E19 |
| 账号状态与游戏会话隔离 | 已实现 | 旧会话绑定、选定账号和密钥恢复、目标重置失效通过 | 游戏A/B/A切换已通过E19 |
| 重置、备份、失败回滚 | 已实现 | 目标重建、其他账号、失败重试和副本恢复通过 | 管理页面已检查 |
| GetVersion、PreLogin、CheckAccount、IamAlive | 已实现 | 两个独立官方响应及加密 HTTP 测试通过 | 已用于进入主页 |
| Login/Login2 账号投影 | 已实现，部分模块保留旧兼容基线 | 余额、隔离、重启、重置及旧进度兼容通过 | 主页、队伍、钢铁侠详情通过 |
| SyncData、RenewData | 背包来自数据库，其余旧兼容基线 | 投影、隔离、重启、重置通过 | 启动收到并继续进入主页 |
| AttendanceInfo、ViewEnhancedHeroRank | 资源来自数据库，其余旧兼容基线 | 投影及隔离通过 | 启动和角色页面收到请求，签到发奖待实现 |
| GetAchievementList | 资源来自数据库，任务沿用新号兼容基线 | 资源投影及隔离通过 | 启动收到并继续进入主页，任务变更待验收 |
| ChangeNMSCommonLog | 兼容确认响应 | HTTP 及响应形状通过 | 已观测启动请求 |
| 普通剧情结算与基础成长 | 待实现 | 待进行 | 待进行 |

当前Release构建零警告、零错误，18项.NET测试、8项Python离线测试、5项采集工具测试均通过，EF 模型与迁移一致。旧项目全套测试在当前 Python 3.14 环境存在原生依赖与资料缺失问题，先前结果为 848 项中 78 失败、134 错误、15 跳过，迁移时仍需逐项检查适用性。

## 接续顺序

M2本轮已通过；用户要求今晚收尾，下一会话从M3开始。

1. 恢复planning-with-files、阅读本轮交接，复用已保存E16/E17快照及隔离库，不重新采集同一登录状态。
2. 使用当前客户端与最新text资源补丁核对GetStoryInfo、StartStory、FinishStory，选一条普通剧情开始/结算链路。
3. 选择当前初始号可执行的成长操作；将资源、角色与进度写入纳入统一事务和代次协调，验证重试、回滚与重置交错。
4. 历史排名循环、日历及运营模块按相关功能补证据。旧invalid xxx校验和新游戏报错仍须按用户约定审查，不因旧测试要求而移植。

历史 E12（2026-12-12）：MuMu ADB 端口为 16384，当时 root 返回 uid 0，游戏通过新增 server_info.txt 指向设备本地 18080，再由 ADB reverse 转发到主机 5080。配置沿用 12.2.0 基线，原状及哈希见 E12。12 月 15 日重装后配置和转发均已消失；接续必须核对当前状态，不能直接沿用这段历史记录。

## 12.4.1 封装与预登录核对

E09 为当前 ARM64 方法边界内的反汇编，保存在 `research/private/12.4.1/login-bounded-assembly.txt`。边界由 E06 相邻方法地址确定，ELF 重定位用于解析字符串引用。已核对 `MakeHeader` 的 FF 标志、三字节大端正文长度、随机字节和 ASCII 会话，空会话使用 22 个零。`GetRoutine` 优先使用会话包密钥，加密正文后调用 `MakeHeader`。`PacketDecode` 尝试首选密钥并回退另一密钥，随后调用原始 Snappy 解压。`UsePacketKeyFirst` 对 GetVersion/GetNotice 优先使用启动密钥。

`PreLoginOK` 在会话长度至少为 26 时取末尾 8 字符并从会话移除，再取 cID 末尾 8 字符拼接成包密钥。账号 ID 来自 `desc.uID`。静态结论现已用于实机启动并进入主页。PostSSL 使用公共完成路径，`CryptUtil.Decompress` 在 Snappy 异常后直接用原始字节解 UTF-8，支持 AES 包装的纯 JSON。Login/Login2 使用 Snappy，刷新操作使用纯 JSON，均已被当前客户端接受。

E10 为当前 `classes2.dex` 中 `com.seed9.unityplugins.UnityPluginCommon.getAesKey` 的方法指令，已定位 const-string 与 return-object，确认启动材料与旧实现一致。检查产物保存在 `research/private/12.4.1/java-bootstrap-evidence.txt`，文档省略具体材料。

上一轮 Ghidra 无边界反汇编造成内存耗尽，Java 进程已退出。本轮改用 Capstone/pyelftools 对有限方法区间检查。旧 Ghidra 输出只包含不完整函数，结论采用本轮边界明确的结果。

## 当前版本公共响应与实现决定

E11 为正常无凭据请求 `POST https://gs-mherosgb-game.netmarble.com/NM/GetVersion`，正文为 `platform=0&ver=12.4.1`。HTTP 200 返回 128 字节，SHA-256 为 `b1c2ca41426bfe4fea011d92911fcfd78e0d69aaae809ceb4d11b498a8f8c720`。AES/原始 Snappy 解码后为 err=0、now=1797064734、desc.ver=null 和 nslc 数组。原始资料保存在忽略目录，公开 fixture 供独立解码测试。旧版包含 1,015 条资产记录的 GetVersion 未用于当前响应。

E11 的空清单曾使标题页触发 `JSON_00000002`。E09 的 `PatchSystem.<PatchCheckRoutine>d__61.MoveNext`、RVA `0x2267474` 将空资源清单映射至 `PATCHLIST_ZERO=2`。E13 使用同一公共接口、请求正文 `platform=0&ver=12.4.0`，返回 94,336 字节，SHA-256 `079dac38b671cfdd4cc764f67a29dc9f96a4b7738c0dac2a150299adc55e43e2`。其 1,029 条资源与本地 bundle 全部匹配，已作为启动清单。提取工具要求清单非空。

游戏 HTTP 入口采用畸形请求 400、未知会话 401、未选账号 PreLogin 503。未实现操作最初返回 501，实机触发通用网络故障，现沿用旧服务的游戏错误形式，通过 HTTP 200 返回当前密钥加密的 `err=1` 和 `desc="unsupported local operation"`。客户端可继续启动。GetEventGrowthSupportInfo、CheckSpecificAchievement、GetChatLoginHash、GetEventHeroBattleRankingReward、GetNotice 等仍返回该错误，相关功能待实现。游戏写入用例接入时需复用账号代次、事务和管理操作协调路径。

E14 的 GetAchievementList 抓包只用于核对字段形状，内容值取 E03 新号 Login，已确认的余额和个人等级取数据库。未包含的任务可选字段及日切语义继续核对。RenewData 按旧 account_store.py 的同步读取分支复用 SyncData 形状并投影当前背包。E09 已补充 RenewData.LoadJson、MyData.UpdateAchievementList 和相关回调的有限方法分析。

## E20 普通剧情首关证据与实现边界

- 当前12.4.1小更新 `gamefiles/12.4.1/patches/20261216/text`，SHA256 `623ff9bfa989b678086c1865f1ecafa50a8cf32b7991ca282919ee1e5dbad0a7`。STAGE、STORY_FIRST_CLEAR_REWARD、STORY_CLEAR_REWARD、STORY_EXP、ITEM导出表位于 `research/private/12.4.1/m3/`，逐表哈希与核对记录在 `content-verification.json`。
- 旧真实形状 `F:/Codex/openmff/work/decoded_private/local_guest_story_state.json`，SHA256 `7840ce10acab782bd2f023c337cf5e50b420f59e284de6c27225b3d823a4d1a2`，含GetStoryInfo、StartStory、FinishStory；复打结算原始记录 `F:/Codex/openmff/work/decoded_private/story_1_1_repeat/mff_story_1_1_repeat_004.json`，SHA256 `bc4201b9c9a2324e5afbccffe6150bcc8802fde9391c144cebc9d98f69f8c8b5`。原账号、会话、英雄和物品实例不复制为剧情公用状态。
- 当前12.4.1 IL2CPP有限方法分析 `research/private/12.4.1/m3/story-bounded-assembly.txt`，覆盖PacketTransfer.GetStoryInfo/StartStory/FinishStory及回调、StoryManager.LoadStoryInfo。当前版存在相同入口与关卡/队伍/结算字段；不能据此声称全部玩法语义与旧版一致。
- 当前首关490101消耗4体力，下一关490102。首次奖励两种物品10199001/10199002各300及25000金币，当前经验表478/2791，与旧样本有版本差异。`content/12.4.1/story-content.json`及提取工具可重复生成，不照搬旧奖励。
- 原版旧结算Hero包含gid3/1/7，均60级、经验0，与当前初始号基线相符。升级公式、日首次经验、体力自然恢复、成就、大号剧情迁移与低概率装备完整属性仍待核对；当前阶段不能称成长已完成。未移植旧invalid错误及单一active run限制。
- 当前实现、自动测试与实机状态分开记录：[M3阶段验收](../docs/m3-story-acceptance.md)。用户尚未执行M3剧情验收。后台验收服务启动命令被自动审批拒绝（blocked by policy，无具体原因）；命令未执行，提供用户可运行的前台验收脚本。

## E21 开战前保存队伍与旧项目优先复用

- 用户已运行M3前台脚本进入本地1-1准备页，服务实际记录GetStoryInfo→SyncData→ChangeDeck，截图弹窗错误为unsupported local operation。未出现StartStory；只读查询验收库存档story.runs=0、关卡490101，不重置/删除存档。用户截图已归档 `research/private/12.4.1/m3/user-change-deck-failure.png`。
- 直接复用旧模块 `F:/Codex/openmff/server/app/team_transaction.py:prepare_change_deck`，SHA256 `3fc7bcf0df25e5191a4feb8577a217adb6d049c61947e278ae4ccf2425835f71`；参考旧test_team_transaction.py，SHA256 `5bc62048aaaf97b33698b200342cdf0396d321dfd953d1804a5a21c58fcaa0fb`。迁移字段为accountInfo.heroID、curDeckNo、startIdx，不照搬旧身份/请求长度/重复队员等拒绝策略。
- 旧真实采集 `F:/Codex/openmff/work/decoded_private/20260910_211552_20260910_team_item/decoded/` 含5个ChangeDeck；第010样本SHA256 `44c4937a7e20be232f4b74c8c0376256342dc22de8f6382632c77f631ca2f2a7`。heroID是15个完整角色ID（非gid），curDeck是队号，startIdx为5个先发位置，plain JSON响应。当前12.4.1 dump保留PacketTransfer.ChangeDeck RVA0x21956E8和ChangeDeckOk RVA0x2195B2C，现有服务现场也证实客户端会调用此接口。其余版本差异仅在具体缺口补查。
- `tools/extract_team_response.py`从旧真实样本提取完整响应形状，公用字段复用当前已中和的初始内容，真实账号余额、队伍和进度不作为共享默认值。公开 `team-response.json` 和 `Fixtures/change-deck-shape.json` 可重建，原始请求及五份证据只保存在忽略目录 `research/private/12.4.1/m3/change-deck-evidence.json`。
- TeamService按现有IGameAccountStore事务路径迁移字段与回执；重复保存不产生消耗，旧回执不回滚较新队伍。自动回归补齐完整准备流程、登录重投影、重启、回滚及重置/账号隔离；真实客户端修复后的开战与结算仍待用户验收。
- 用户新增长期要求已写AGENTS及重建方案：优先查旧代码/抓包/测试/文档并复用，不能从零重复逆向重写已有功能；仅具体缺失、不兼容或已证实缺陷再补分析，质量和旧校验审查不省略。

## E22 重登后1-2锁定的通关记录缺口

- 用户确认首关开战、结算和首通奖励一次性均正常，唯独重登游戏/重启服务后1-2重新锁定。只读验收库可见themeInfo.normalInfo.stageID=490102及firstReward=[490101]，成功结算回执4份，通用stagePlayInfo.stageClearInfo却为空。原始诊断 `research/private/12.4.1/m3/relogin-progress-diagnosis.json`。不是数据库丢档，不清库或重新发奖。
- 先复查旧account_store.py剧情结算：只拷贝themeInfo，同样缺少通用通关记录。复用已保存的E17当前版大号Login证明记录形状为{id:490101,cc:3,br:3}；当前STAGE表490102.requireClearStageId=490101。公开脱敏结构fixture `tests/MFFemulator.Tests/Fixtures/story-clear-progress.json`。
- 复用既有inspect_story.py有限分析工具，仅补核对旧实现缺口：StagePlayInfo.StageClearInfo.LoadJson（0x1FB62D8）读取id/cc/br，IsStageClear（0x1FB68F4）对普通关卡读取cc>0，IsStageOpened（0x1FB7B3C）在0x1FB7FF8读取StageData+0x28的requireClearStageId并检查。StoryManager.LoadStoryInfo只更新firstReward等，不用normalInfo.stageID判断通关。证据 `research/private/12.4.1/m3/story-progress-assembly.txt` 和 `story-clear-record-assembly.txt`。
- 修复在结算事务内保存通关条目，并在Login使用同一视图；成功回执补齐旧库缺失条目但不覆盖已有条目、不重放奖励。旧回执未记录存活人数，未知br置0不臆造；修复后新结算记录aliveCnt，保留最佳评级。GetStoryInfo事务保存补齐结果，原始回执及奖励不变。
- 最新30项.NET回归通过，包括重启后的Login通关前置条件、旧M3缺口修复、不动其他关卡与扩展字段、失败/回滚/重复请求不多算。用户其余玩法已反馈通过；此修复后的重登解锁仍待实机确认。

### E22 最终实机结果

用户在修复通关记录后明确反馈“没问题了，继续”，确认1-2解锁在游戏重登及服务重启后保留。此前开战、结算、复打和首通奖励不重复已经通过。普通剧情1-1、队伍和存档构成已验收切片，基础成长仍待后续阶段。

## E23 第一章扩展与普通技能成长

- 前阶段E22已由用户确认通过，本阶段先检索旧hero_skill_transaction.py、account_store._enhance_skill、旧测试及真实技能采集，迁移普通技能的替换、金币、响应与英雄+转移回执语义，不复制旧invalid及多材料堆叠拒绝。旧事务源码SHA256 `f68c3bf404131cc86effb5645fbb6b64288ea0118104012a47aa0a9d6d7f5475`。
- 直接复用旧 `work/extract_skill_catalog.py`（SHA256 `d2fb4730e778d3121e0c570285b71cb72fe9fb9ad441f89e589df8f388b40b1b`）读取当前text（SHA256 `623ff9bfa989b678086c1865f1ecafa50a8cf32b7991ca282919ee1e5dbad0a7`），得到168531行、20816组、130498条转移。迁入本项目tools，仅移除旧WORK_ROOT/vendor搜索路径，分组/费用/锚点逻辑不重写；迁移后完整目录与旧工具当前输出相同。
- 从初始六名英雄现有技能组选择150条普通无材料转移，另120条高级材料转移待实现。公开skill-content.json记录当前来源和范围。钢铁侠100013501→100013502金币50000、2→3金币130000，当前表与旧真实样本一致。
- 旧真实抓包 `F:/Codex/openmff/work/decoded_private/hero_skill_upgrade/mff_hero_skill_upgrade_002.json`，SHA256 `16c06211bc5d88dde123c35f8c2b0ecb3d5570ce75ab34f71a858f4e0358d46a`；EnhanceSkill请求heroID/heroGroupID/skillIDs，skillIDs为Base64编码的before-after；响应plain JSON中的skill为完整技能列表、coin及ugi为操作后余额。公开Fixtures/enhance-skill-shape.json只含无账号字段形状及公开角色技能锚点。
- 同一阶段按当前STAGE/STORY_*及ITEM扩展第一章490102/490103：每次4体力，首通金币65000/85000，其余首次物品按表生成。完整通关三关总首通金币175000，可正常衔接两次普通技能1→2，各扣50000；不调整初始余额。
- 当前bundle直接提取的story-content、skill-content及协议shape逐字节重现，报告research/private/12.4.1/growth/content-verification.json；完整当前目录和原始HERO_SKILL仅保留research/private，依赖环境/.local均不提交。运行内容中不复制真实玩家余额/技能/任务状态。
- .NET34/34、Python离线/内容12/12及采集5/5通过，Release全解决方案0warning/0error。HTTP回归覆盖三关→技能→宿主重建→Login，事务回归覆盖费用/回执/并发/迟到请求/失败回滚/重置/账号隔离。新关卡与技能实机待用户集中验收，见docs/m3-growth-acceptance.md。

### E23 第一章与基础技能最终实机结果

用户已完成本阶段测试并明确反馈未发现明显问题，确认第一章/普通技能及重登、服务重启存档保持。此为真实客户端验收反馈；不包括高级材料技能、其他技能组、后续章节和周期玩法。

## E24 审查跟进与排名响应英雄组

- 用户审查建议基于0764e67，当前275455a已推进基础成长且实机通过；逐项采纳/延后依据见docs/review-followup-2026-12-16.md，开发原则去重后补充AGENTS。
- 当前本机M3日志为UTF16，807个操作中556条ViewEnhancedHeroRank；M2历史日志477条操作中419条排名。重复现象存在，不据此直接推断全部原因。当前兼容响应hgi始终1；旧真实team_item的32份成功排名响应均回显请求hgi，私有核对research/private/12.4.1/review-followup/rank-group-evidence.json，公开字段证据Fixtures/hero-rank-group-shape.json。
- 修复AccountResponses按请求hgi投影英雄组，保留已有响应形状、账号余额和兼容score/rank，无新增请求拒绝、限流或游戏错误。HTTP回归对所有已观察的不同英雄组逐项核对，确认不写账号进度或英雄。排名评分完整计算与请求循环是否减少仍需后续实机日志，不能将字段修复等同全排名完成。
- 新增公开Windows/Ubuntu CI、模型快照回归与最小离线抓包依赖。干净公开文件导出无账号库/资源/私有样本，restore/tool restore/Release/.NET36/Python12+5/模型检查/PS5.1和7各5项通过；本机依赖复用项目缓存。托管环境运行结果以实际GitHub Actions为准。
- 只读测量当前M3库131072字节、story60507/10场、teamReceipts6088/7条、skillReceipts2478/3条，未修改、裁剪回执或迁移运行库。下一阶段在扩大剧情前迁移独立回执存储并验证旧存档和备份。

### E24 托管CI最终结果

代码提交293d5bf1920313c3904ffbb0b73ce77c40193c29的GitHub Actions运行49724583093已completed/success，Windows与Ubuntu作业均success，已通过公开Actions API核对；[运行链接](https://github.com/Suryxin0/MFFemulator/actions/runs/49724583093)。本地结构解析、公开文件导出与云端实际执行三个结论分别保留。本次后续文档提交只记录该已完成运行，不冒充排名实机验收。

## E27 12.4.1物品静态索引、GM与单技能跨级修复

- 物品静态值来自12.4.1 text的ITEM/ITEM_PACKAGE/STRING，中文来自同版本Localization_zh_cn，类型枚举来自当前dump.cs；源路径、SHA256及旧12.2语义参考版本记在content/12.4.1/item-index.json.gz的source。当前47,747物品/131类型、3,348礼包/14,745奖励行；当前名称全覆盖，说明缺键留空。目录包含装备/卡片定义，不等同其完整实例逻辑。
- 对全部47,747行核对ID、类型、grade、maxStackCount、sellPrice、useValue与当前资源相等；全部礼包ID也匹配。压缩大小1,444,363字节，SHA256 b22fcc4f1412d315f915cce627a20f43fab2a2e1aa69606298834795c5a67ea2。原始资源仍私有。验证摘要research/private/12.4.1/phase14/item-index-verification.json。
- 旧项目item_reference及角色/装备/卡片/ISO8提取器复用入口见docs/static-content-catalog.md；旧字段语义/实现状态以12.2历史标记，未知逐模块核对，不作为当前规则。GM经现有账号变更锁/事务、InventoryChanges与AdministrationEvents写入，同一账号状态由Login投影，无第二份存档。
- 单技能跨级沿当前相邻边累计费用；测试1→4累计389000金币，包含保存失败回滚、重试回执与持久化。只支持当前已迁移的普通技能，不声称已完成材料型高阶技能。
- 最终69.NET和公开文件独立导出69.NET、17Python/5采集、Release0warning/0error、模型一致、双PowerShell各5项离线检查通过。TRX为phase14/test-results/module-final.trx与public-phase14.trx；GM用例含多堆增减、账号隔离、审计插入失败回滚、游戏写入竞争、宿主重启和Login投影。
- 用户已进行部分实机，原验收库实际已升级到4项迁移，保存12场剧情/12条开始索引/2条成长回执（只读检查摘要phase14/runtime-readonly-state.json）。不清库或回退历史副本。本轮未写原库/改设备或网络；当前修复+GM与Phase13剩余项集中补验，未冒充实机已过。工作区未提交推送，无本轮托管CI。

## E26 Phase13第二章与角色基础成长模块

- 复用旧hero_summon_transaction、hero_rank_mastery_transaction、hero_exp_chip_transaction、hero_skill_transaction、inventory_ledger及自动装备机制，按完整模块实现召唤、适用经验/等级、芯片、普通技能、升阶、精通和第二章，不移植旧invalid/多堆拒绝等分支。
- 静态数据重新提取12.4.1 text（SHA256623ff9bfa989b678086c1865f1ecafa50a8cf32b7991ca282919ee1e5dbad0a7）。当前294英雄组/47747物品，比旧目录新增4组/1010物品；本模块255普通T1组含294/296，其他原生机制不冒充支持。目录4632星级形态、1530精通、59经验阈值、6芯片、6120自动装备行和16225普通技能转移。
- 真实旧召唤样本：work/decoded_private/20260914_223143_20260913_aro/decoded/*_008.json；升阶/精通：exp_chip_20260906_000124/awakening_complete_decoded/*_002/005.json；芯片：同会话decoded/*_013.json。来源哈希保存在hero-growth-shapes.json，协议形状12.2.0，中性公共片段替换源玩家状态，12.4.1客户端本阶段待验收。
- HeroGrowthReceipts独立表与资源/角色/Agent同事务。升阶替换ID、保留技能等级、更新队伍；共享背包增减与实例水位。新模板/导入保存自己源数据的ARO，兼容响应不覆盖已存进度。
- 66.NET、17.Python内容/离线回归、Release0warning/0error及EF模型一致通过。覆盖自然产出整链、加密HTTP/持久及新会话/宿主重建、Login2、低等级与自动装备、身份/技能/多堆扣料、迟到/并发重试、各类写失败、重置两保存点失败、隔离、备份、Down/Up未知字段及null保持。
- 原验收库仅只读在线备份，phase13/save-copy-01副本通过10场/10索引逐载荷、资源/英雄/会话/其他进度保持、幂等、成长Down/Up、恢复和完整性/外键，summary.json记录原库语义哈希不变。原runtime未升级/清空/重置，未操作设备或网络。
- 6份运行内容/字段样例逐字节重建通过，公开摘要research/hero-growth-content-12.4.1.json，复现tools/verify_growth_content.py。TRX为research/private/12.4.1/phase13/test-results/module.trx。范围、未决语义与集中实机见docs/phase13-growth-acceptance.md；本轮未推送新提交或取得本轮远端CI结果。
- 首经验日切/动态加成、低概率装备完整属性及原生高阶机制仍待后续；芯片当前剧情无必得来源，实机缺材料如实记录未做。旧大号未存ARO的真实Agent状态仍待其原资料，不能把E16初始基准当大号事实。

## E25 剧情战斗与回执独立存储

- 继续复用已验收StoryService结算与AccountAdministration事务，核对旧 `F:/Codex/openmff/server/app/account_store.py` 的开始/结算回执；未采用旧单场限制、16场裁剪或invalid拒绝。只迁移存储，不增加玩法规则或奖励调整。
- 新增StoryRuns/StoryStarts，以账号/代次/gameKey及开始签名索引，保留单场完整JSON、未知字段、null和多个开始签名。热点story保留themeInfo等根字段，登录不查询历史表。启动及导入工具在监听/写入前完成结构和旧数据升级。
- 旧数据转换在线备份后，同一事务复制并保存，再去除旧JSON字段；保留旧通关修复且不重放奖励。EF Down逐键回填当前代次历史后删表；未使用会删除嵌套null的递归合并。
- .NET50/50通过，新增14项存储专项用例，覆盖真实旧schema、账号/代次/资源/会话保持、成功/失败/未结算场次、原回执重放、重跑、未知字段、两个保存点失败、备份失败、冲突/失联索引、重置失败及隔离、备份恢复、Down/Up、启动后加密HTTP重放和热点读取边界。原业务失败回归补查新表回滚，未削弱旧通关断言。
- 实机验收源库仅通过SQLite在线备份读取，转换只发生在 `research/private/12.4.1/story-storage/copy-1d592aa0/mff.db`。10场战斗/10条开始索引语义全部相等，账号、资源、英雄、物品、会话及其他进度不变；热点story60507→709字节，减少98.83%，历史未裁剪，不代表总库空间或耗时基准。升级幂等、完整备份、Down/Up往返、integrity_check和foreign_key_check通过；摘要同目录summary.json。恢复文档的EF CLI Down亦在额外副本实际通过。
- Release全解决方案0warning/0error，模型与迁移快照一致。新存储实机验收留待下一玩法阶段集中核对；原运行库未迁移，不宣称本轮新增了章节或材料成长。公开使用与恢复说明见 `docs/story-storage-migration.md`。

### E25 托管验证

代码 `8bfceaf2a285160864e45b4a07b37c7cab226c83` 已推送main，远端SHA核对一致。实际[运行49729293249](https://github.com/Suryxin0/MFFemulator/actions/runs/49729293249)completed/success，Windows job153191290876与Ubuntu job153191291140均success，已通过Actions API核对。包含50项.NET、Python、模型迁移及PowerShell回归；私有摘要 `research/private/12.4.1/story-storage/remote-ci-status.json`。后续仅补录结果的文档提交不混称为该代码运行。


## E28 999哨兵堆叠修复与后台刷新反馈

- 用户实机指出999不应分堆。复核旧inventory_ledger.py及test_inventory_ledger.py专项，与旧IsLimitedMaxCount分析一致；目标12.4.1同函数RVA0x1e865d8、比较0x1e8666c确认999排除上限。
- 当前索引语义已正确，根因是InventoryChanges.Add使用原始maxStack分堆；仅修复999增量，保留历史ISN/回执、不迁移或合并原库存。41项相关专项通过，证据.local/stack-semantics-20261216/summary.json及test-results/stack-regression.trx。
- GM刷新实机反馈与当前无推送/响应局部更新一致；货币含ugi、道具按ISN回写。完整客户端刷新路径未穷尽，本轮按要求不修复，说明docs/stack-semantics-2026-12-16.md。


## E29 本轮实机反馈与后续路线

- 用户明确反馈“目前测试没有问题了”，标注999修复后新增2500单堆。本轮已测范围登记通过；没有重新逐项声称全部重启、排名循环或全断网专项通过。
- 已恢复原计划并开始查旧clock/account_store签到、当前StoryService/任务响应与12.4.1元数据，形成docs/next-development-roadmap-2026-12-16.md。旧时钟机制不是恢复公式，旧签到样本领取不是完整每日任务，具体规则继续补证。
- 本轮只做资料核对、验收/路线文档和工作区快照，不新增生产功能、不重复跑测试或操作原库/客户端。新快照.local/development-roadmap-20261216/accepted-workspace.zip。


## E30 Phase18装备、英雄类型与真实解锁前置
- 目标12.4.1 GAME_CONFIG + 当前STAGE：类型540301(派遣3-1)、ISO8 540103(1-3)、URU 540104(1-4)、特殊装备540205(2-5)、神器540402(4-2)。类型另需60级及pg>=1。SetTabLockState/SetMaterialAndLock→UnLock.IsStageClear→StagePlayInfo链已做当前有界核对，截图留research/private/12.4.1/phase18。
- 从当前text重建两份配置，装备33336行/32160边/294组/60EP/192属性组；类型7629形态/144规则/5券。原始HASH和产物HASH、当前测试数字在equipment-content-12.4.1.json。
- 普通材料装备单次/自动/属性及英雄类型强化/券已接线，99.NET/22Python通过；现金装备、潜力和派遣未冒充完成。当前原客户端实机pending，未动原库/设备/网络。详见docs/phase18-hero-development.md。


## E31 Phase19潜力、阶级及等级
- 当前text SHA256仍为623ff9bfa989b678086c1865f1ecafa50a8cf32b7991ca282919ee1e5dbad0a7。独立提取器重建7989形态/517阶级材料规则/2628潜力行（294/138/6组首二三潜力）、5600EXP行及36材料经验映射，产物摘要见higher-growth-content-12.4.1.json。
- 当前OpenHeroPotential/UpgradeHeroPotential/PHUseHeroMap/UpgradeHeroTier发送与回调有界证据在.local/higher-growth-20261216/current-tier-wire.txt及ready-and-level.txt；旧机制来自hero_potential_transaction、hero_potential_enhance_transaction、hero_tier_transaction、hero_level_transaction，不引入旧白名单/单堆拒绝/固定目录计数。
- 新后端支持三段潜力开发/强化、PHUseHeroMap及普通T2/T3晋升。开发消耗已存psp，不产生探索点或写关卡。当前T4折扣、探索点真实产出、材料型高级技能、潜力券、原生角色低等级养成等缺口明确见docs/phase19-higher-growth.md。
- 全量119.NET/26Python通过，新增20.NET含三潜力/等级、完整T2→潜力→T3加密HTTP、宿主重建、旧回执Down/Up、失败回滚/并发/隔离/重置备份。原客户端实机pending；无真实库、服务、设备或网络设置修改。


## E32 Phase22开发测试隔离与正确性核查
- 用户采纳GPT6.2审查建议，本批范围仅测试工具/正确性/内部契约/兼容迁移。新增DevTools可创建三段潜力人工起点、快照核验/恢复；生产服务不注册测试操作，不改真实库，客户端实机尚未验收。
- 现12.4.1 WWWUtil.AddDefaultPacketParameter(0x1758854)用UnityEngine.Time.realtimeSinceStartup构造cKey；Retry(0x1759568)继续使用WWWData调用GetRoutine(0x1759264)，未重新追加cKey。证据.local/review-improvements-20261216/request-identity.txt、request-retry.txt。
- 当前SynastryIntensionPopup.OnClickIntension(0x1628a3c)、PanelHeroPotentialEnhance.OnClickEnhance(0x158f48c)先读MyData.Coin与费用比较，不足时SYS_NOTENOUGH_GOLD原版提示，不走后续升级提交。本批据此不新增服务端余额拒绝；人工构造的不足余额测试与正常客户端范围区分。
- 基础HeroGrowthService.Rank此前只改队伍未改repHeroId；已与高级Tier共用最小引用维护，并验证代表/非代表、重登投影及原有失败回滚。
- 旧迁移处理列表曾改变，本批新增NormalizeLegacyGrowthReceipts归一已应用旧Up后留下的记录；冲突/未知项不覆盖。隔离旧库、写失败回滚和备份恢复通过。


## E33 Phase23/24 当前养成反馈修复（2026-12-17）

- 公开汇总：[Phase23/24完整状态](../docs/phase24-growth-fixes-2026-12-17.md)。当前text源SHA256为623ff9bfa989b678086c1865f1ecafa50a8cf32b7991ca282919ee1e5dbad0a7。35,796技能边/15,256材料边；数据为12.4.1，协议及幂等机制复用旧证据，版本边界不混称。
- 原生RenewData无条件默认0覆写levelupPopupTabOpenYn与材料type3独立门控；原生证据`.local/phase24-followup-20261217/flag-parse.txt`、`renew-callpath.txt`。服务端仅保留Login的原值，UI实证待验。
- 当前BUNDLE_EACH为TextAsset Base64 UTF-16LE TSV，3,809条；全部132个anim_* ZIP按当前MD5/长度/CRC通过；私有资源、manifest、下载来源及SHA256在`research/private/12.4.1/bundle-each/`，不提交Git。
- 官方CDN配置的真实token解决此前错目录404；证据`research/private/12.4.1/phase24-device-20261217/cdn-probe/`。两个10字节设备缓存之一属于shop，不直接证明动画请求失败。
- 当前模型/制服动画链与RVA见`.local/phase24-followup-20261217/animation-current-chain.txt`。Hulk/CaptainAmerica/IronMan解析为AnimationClip，不是视频；PC/MuMu真实HTTP逐字节结果`real-resource-http.json`。没有原客户端成功播放结论。
- 最后源码全量143.NET，33.Python、5采集及双PS回归通过；公开独立导出与GitHub结果以阶段页最终补录为准。用户活动库进度未写，只有连接工具元数据和设备新增cdn.txt。

## E34 Phase25：普通 T4、ISO‑8 及制服

- 浩克失败由仅接受 T1/T2 的后端分支造成；当前就绪谓词见 `.local/higher-growth-20261216/ready-and-level.txt`，费用来自目标表 `HERO_TIER_UP[2:3]`。用户原测试账号 2 的实机操作已通过；前后只读存档对照在 `.local/phase25-live-setup/t4-before.json`、`t4-after.json`。标准价只扣一次；未验证活动折扣。
- ISO‑8 内容和制服规则均从 12.4.1 text 独立重提并字节匹配。产物哈希、已接操作和证据边界见[Phase25](../docs/phase25-growth-2026-12-17.md)。客户端声明及 URL 字符串与旧事务相互核对；响应随机语义仍区分旧版依据与当前验收。
- 制服 E16 Login 明确提供 10 条 `costumeInfo`，与原 Login 兼容片段一致；E17 提供各自独立快照。旧存档没保存该字段时，默认显示不证明拥有。新号、显式空数据、独立账号和旧库缺片段均有隔离投影回归；未回写既有账号，也未把过往快照重导入。制服交易尚未接线。
- ISO‑8 首轮实机说明与截图：进入套装窗口、+4→+5 混合觉醒触发通用 unsupported；其余已测项目暂无问题。当前客户端有 `GetHeroPopularISO8RankInfo` / `GetISO8PopularRankInfoOK`，榜单数据为旧 `iso8_popular_rank.py` 12.2 脱敏历史快照（非实时 12.4.1 数据）。只读夹具基线与后续回执区分六星强化 +5 和红星觉醒材料；已移除觉醒的材料强化零误判，未改洗词条限制。
- 用户确认两处专项实机通过；服务端观察到 `UsedHeroRank` 与 `ChangeISOSet`，隔离库扣费和升级回执对照见 `.local/phase25-live-setup/iso8-recheck-confirmed.json`。混合觉醒实机为普通六星强化 +2 强力能源一颗加四颗成长能源；六星强化 +5 混乱能源是自动回归，不冒称同剂量同品种实机。
- 库存收尾：旧 ISO‑8 解码样本 015–028 等保留锁定/出售/分解形状；当前发送及回调证据见本地 `.local/iso8-module-closure/native.txt`。当前批量界面用 `CombineISO8Multi`，不是旧 `AllCombineISO8`，后者尚无可达入口或当前成功回包证据。分解规则来自已提取的当前 `convert` 目录。见 [对外范围与实机清单](../docs/phase25-iso8-module-closure.md)。

- 用户确认 ISO‑8 库存验收通过；隔离库脱敏回执摘要为本地 `.local/iso8-module-closure/live-acceptance-summary.json`。实际记录到锁/解锁、两颗五星批卖共 +100 金币、六星分解 −5,000 金币并产出 `7106 ×1`，以及三笔直达觉醒；并非全配方或自然获取验收。

## E35 Phase26：英雄本体养成（2026-12-18）

- 旧潜力、觉醒、晋升与原生英雄事务用于核对机制；12.4.1 的数据来源、提取器、产物 SHA‑256 及回包差异见[Phase26 记录](../docs/phase26-hero-closure.md)。自然获得券、探索点与活动价格不由旧规则推定。
- 旧隔离档中的同阶 EP 回执与目标客户端的续发条件能解释 +17→+18 中断。修复后专项隔离档只读回执确认第一件装备分别尝试 2、19、28 次跨到 +18、+19、+20，付费水晶与金币不变；用户确认修复。数据库和原始回执均不发布。
- 联合实机与专项实机分记；最终 195 项 .NET 自动通过，无待迁移。此前该批 41 项 Python、5 项采集及 PS5.1／7 各 8 项开发工具检查通过；内容独立重建字节一致。

## E36 Phase27：12.4.1 制服

- 规则在当前 text bundle 的 UNIFORM_UPGRADE、RANDOM_OPTION、UNIFORM_SYNERGY 与 GAME_CONFIG 等表；可复现生成的规则和商品快照哈希见 [Phase27](../docs/phase27-uniform.md)。
- 本地 12.4.1 备份商店版本 `1796814979`，只投影 1,026 条制服商品。商品 ID、`pT`/`pID` 和开放窗口不可按制服组统一替换。例 `70234`（过期标志 385）与 `72234`（季节券 449）均指向格温侍假日派对。无旧版强开／转水晶。
- 当前本地证据位于忽略目录 `.local/phase27-uniform/`：出入参、`LoadShopTable` 的 `goodsList`、组合折扣依赖另一件非试用制服、首购标志由 Login2 读取。拆分自动验证和实机验收；后台运营资料不伪造。

## E37 Phase28：乌鲁与奥丁

- 12.4.1 text → `tools/extract_uru_content.py`：208 个物品、31 张增幅图案、8 条觉醒材料规则和 66 个合成候选池，产物 SHA-256 `8f4f6bc9a1234429c3e984fe575fc60a11ed8af496f53e918543b0f66a4916b6`。
- 用户调整决定，批准合成使用独立的 12.2.0 官服历史权重。只导出权重，按 12.4.1 候选校验，而非旧价格或旧限制；`tools/extract_uru_compat_weights.py` 产物 SHA-256 `e7808b10a009aaced921feda242b932013f3f99abc213c752644abb11ef0d27a`。
- 旧 09-13 会话 029、034、042、043 补足装备位觉醒和合成证据。装备位每实际一次扣一颗库存同款，到成功停止；普通库存是两颗。旧会话仅用于语义和回包，不发私有数据。目标 ARM64 回调／调用证据保留在 `.local/phase28-uru/native.txt`；详见[Phase28](../docs/phase28-uru.md)。

- 用户确认 Phase28 实机未发现问题；独立库只读核对三种合成及两种奥丁觉醒等回执，装备位合成 7 笔、装备位觉醒 1 笔。保持当前概率来源和分支未专测的边界；未对正式库写入。

## E38 Phase29：神器

- 12.4.1 本地 text 交叉校验 1,099 件 type 8 神器、1,120 个词条组；主属性 4,396 行权重均为零。经用户批准，仅将与所有目标候选一致的当前四种本能的 12.2.0 历史权重导出为独立兼容配置。未混入旧费用、候选、转移或普通词条权重。
- `ArtifactTransPopup.Show` 的当前同组/跨组分支与旧后期事务互证；当前变更属性回调读取更新物品及可选装备值。片段保留在 `.local/phase29-artifact/`，原始资料及私人状态不进仓。部分进度的替换行为没有确定的官服证据，用户确认保留当前本地规则，非官服取证。
- [Phase29 实现及测试记录](../docs/phase29-artifact.md)。独立测试档的 4‑2 前置和材料是人工设置，不是自然流程证据。
- 用户实机反馈未发现问题。两张跨组替换截图核实 +5 旧神器的双向预览分布（+5／45%、+4／40%、+3／10%、+2／5%）。截图为装备前预览，不含部分强化进度或结算结果，不能作为官服进度转移证据。原图未入仓。

## E39 Phase30：特殊装备／C.T.P.

- 12.4.1 text 的 ITEM/SPECIAL_GEAR 为逐件匹配的 291 项，引用 380 个 RANDOM_OPTION 组，当前静态权重每组合计 10,000。提取入口、版本与哈希见[本阶段记录](../docs/phase30-special-equipment.md)，没有混旧版概率或旧错误。
- 当前 HeroInfo 的第二槽谓词选择 slotNo=2。批量强化 SendUpgradPacket 与单次共用 EquipSpecialEnhance；自动洗炼共用 EquipSpecialChangeOption。当前二进制有界调用记录仅留 .local。
- 旧两批证据验证双槽、普通强化 rt=0/1、洗炼普通结果、精炼普通成功。12.4.1 普通强化预览使用目标档的 maxPoint，累计进度规则可以解释旧 +200、再 +200 及投入 +405 余 5 的成功样本。rt=2/3 的实际触发、精炼大成功与交换券的目标版成功回包仍待实证。制作明确后排。
- 当前 `SelectCTPConvertPopup` 的库存谓词检查 C.T.P. 和券的同档条件，背包／装备位入口都从原装备读取品级。普通／强力／灿烂券按同档回归，未新增客户端错误码。普通强化预览按类型和品级命中本地规则，当前 `ITEM_MIX_SPECIAL` 只有 type-7/9。type-312 能量电池的独立使用路径仍待证。
- 12.4.1 官服现有 Login 和 RenewData 都带 `specialGearAwakenOpenYn=1`、`specialGearAwakenReset=1`，SyncData 都缺这两个字段。客户端 RenewData 无条件读并覆盖，缺省为 false。库存工作选择按品级和两标志设精炼位。背包券沿 `UseItemOk → MyInventory.AddJson` 按 ISN 合并，现有 C.T.P. 的 ID 保留而词条覆盖。采用同事务删除旧项、加入新项；新 ISN 是本地兼容实现，官服成功包仍待独立证实。

## E40 Phase31：漫画卡

- 当前 ITEM type 106：882 件、124 组；CARD_QUALITY 5,208 行，当前 31,290 个基础／精工属性候选组的权重和各为 10,000。35 图鉴组、23 玩法键／43 映射。使用 12.4.1 数据而非旧数量；提取入口、来源与哈希见[阶段记录](../docs/phase31-comic-card.md)。
- 旧双卡组与用途写入、装备/卸下、锁售的实现和测试用于状态及回包参考；图鉴以客户端读字段和旧事务为据，未实机。卡组保存关系和背包 wear 原子更新，不提早写旧档显示默认。
- 品质和颜色使用 E41。普通词条由当前卡自身静态表抽取，42 个精工词条组逐组与公示校验。快速合成当前确认分别统计同星库存卡和成长材料。当前公示以旧成功请求／回包为结构参考，不使用旧概率。
- 二次精工券 9851–9856 的 `ITEM.useValue` 映射 1–6 槽；12.4.1 简中材料说明 25322–25327、确认说明 13199、预览及回调互证前 N 槽改色、重置精工词条。成功回包结合当前读取字段准备，尚无目标版官服实测。精工任务、收藏标志奖励仍待共享状态和回包证据。
- `CARD_MISSION`、`ACHIEVEMENTS`、`GAME_CONFIG.CARD_MISSION_UNLOCK` 与本地化互证 14 个选卡条目、24 个相连目标和纳尔传奇第 1 阶段解锁。三个本地 12.4.1 解码会话可见 Login2 任务状态和 SyncData 年度收藏状态，合计 58 笔中无相应选择或领取请求。两项按用户决定随玩法阶段处理。见[阶段记录](../docs/phase31-comic-card.md)。

## E41：12.4.1 官服概率目录

- 12.4.1 / Android build 280093；原生同一采集会话验证大厅分类公布与 18 个完成响应逐项一致，外加商城和制作汇总。20 个完整更新、66,070 行／2,768 组，概率修订 `1797240165`。详见[来源和覆盖](../docs/progression-probability-evidence.md)。
- 历史 C.T.P. 725 行，当前 752（新增跳跃三档模板）。颜色原整数均 333333，原始残差保留。网页公示、原生官服数据、玩法写事务三个证据层分开；不借采集扩大制作等开发范围。

## E41 Phase33：刀剑、徽章和 J.A.R.V.I.S.

- 12.4.1 Android build 280093，同版 text bundle 与公示修订 1797240165 支持刀剑 36 组、徽章支援 24 组、J.A.R.V.I.S. 1496 组候选及权重。刀剑 type 12 来自 ITEM 和 ITEM_CONVERT，客户端材料候选包含成长之剑。独立档实机验证改属性和混合出售修复。
- 同版样本确认普通收藏发物品、支援预览与领取一致、新徽章与重复转换的协议。随机直接到账、信箱自选及 13608 等权采用用户批准的本地规则。英雄面板按内容筛选，用户实机确认徽章加成。
- 原客户端 J.A.R.V.I.S. 入口会提交教程完成，TUTORIAL 的 187–189 和 GUIDE 的零奖励字段支持局外教程接入。独立档确认入口可用并留存芯片事务。未核实的真实玩法与专项边界见[Phase33 实现与验收](../docs/phase33-account-progression.md)。

## E42 Phase34：邮箱和特工

- 12.4.1 实收邮件列表覆盖普通奖励、随机箱及 307 自选。参考旧成功样本并核对当前客户端，批领回包列出本次已领取编号，随机箱生成结果邮件并沿用原到期时间。用户批准未公示的金币箱使用本地权重。旧徽章选择保留邮件编号及历史回执。
- 12.4.1 特工材料、经验、点数和重置费用以当版静态表为准。本地等级榜由用户确认。独立档实机通过，成功事务和保留边界见[Phase34](../docs/phase34-mailbox-agent.md)。

## E43 Phase35 协作收藏和制作

- 目标客户端静态表和简中文本共证协作收藏 8 组、80 成就、等级费用、奖励和代币。当前登录样本验证未领成就的成员及制服清单与账号拥有数据一致。旧两笔特殊属性升级样本用于区分成功与失败回包。
- 实机 v2 保存教程 153 后又发来一笔 `FinishTutorial` 并回退。同版客户端 APK 的协作收藏资源 SHA-256 `D4001CE44A28712C85E03A6F3F4EEFC1AF335AF8D6ACD4DFC766A79D371907F2`，对象 29，声明初始化和收尾两处 `EndTutorial`。该动作读取 `PlayStep`，第一笔成功回调清零后推导第二笔 `tutoID=0`。此编号为 `NONE`，本地按只读回应处理。v3 联合复测后用户确认无异常，只读库确认教程 153 仅一条。
- 12.4.1 概率采集第 38 项 `ExchangeInfo` 覆盖 223 条配方的结算概率，与公示修订 `1797240165` 的 50 个随机成品池配套。旧版 17 条成功制作样本用于协议形状，现版规则走新生成数据。
- 2248 与 2385 的 145 个共同候选均引用相同六星二阶英雄 ID。目标客户端选择页展示二阶获取、升级、以及重复转对应碎片，`HERO_LIST` 显示每名 384。Netmarble 公告确认普通二阶自选三种结果。ThanosVibs 确认普通升阶基线为 60 级、六星、六精通、四件装备 +20；12.4.1 新客登录样本中 6 位候选均另有经验 0、潜力及两种累计点 0。按用户决定，首次获取与低阶升阶均使用该普通二阶基线；2248 的同版实收字段待补证。[官方公告](https://forum.netmarble.com/futurefight_en/view/2196/1898899) · [攻略原文](https://thanosvibs.money/beginners/1) · [阶段证据](../docs/phase35-squad-crafting.md)
- 该登录样本的 24 件 +20 主装备各存八段词条，组别与当版 `HERO_EQUIPMENT` 和 `RANDOM_OPTION` 一致。客户端 `EquipmentInfo.GetAbilityList` 读取装备 ID 对应的当前模板属性，`RandomOption.get_mergyedAbilities` 调用 `Ability.Mergy` 合计同类词条。英雄组 1 第一槽的词条示例：+9 的组 1010900 属性类型 1 的分段值 92，+20 的组 1012000 同类型分段值 223。
- 12.4.1 `ITEM_DESC_2951` 确认「2阶高级升阶券」用于六星一阶英雄。旧项目 `work/decoded_private/20260910_231920_20260910_odin/decoded/*_002/009.json` 为 12.2.0 同人登录及 type 315 领取成功样本：前后均为 60 级、经验 0、潜力三字段 0，精通 0→6、四件 +5→+20，每件前两段词条逐字保留，补齐到八段。用于交叉核对二阶结算与词条继承机制，现版数值仍按现版目录。

## E44 Phase36 商城和普通里程

- 目标版 SHOP_DATA 与 MILEAGE 给出普通里程逐商品 mQ、组 4 累计门槛和各档附件。同版登录和商城状态支持 mC/mCG/nmRT，首三个累计门槛为 5、15、35，客户端详情按相邻门槛差显示。用户提供的普通水晶确认截图核对 50997 的 mQ=100。
- 用户转述官服消费视频的顺序为结算、立即弹窗、里程推进和自动发奖，所附七夜Day 国服黑五画面写明「奖励将通过收件箱发放」，可见蓝色普通和紫色活动两路里程。12.4.1 客户端枚举把里程邮件标为 18。当前实现及留待原客户端验收的问题见[Phase36](../docs/phase36-shop.md)。
- 12.4.1 的 ShopItemData.CheckPrice 按道具 ID 读库存余额，普通订单走 BuyGoods，SetResult 读取里程变化并按商品 mQ 进入原生弹窗。GetPriceString 将现金标价转成小数，道具价格显示整数。本地用未参与当前商品结算的 365 图标投影百分之一积分，始终由本地账号余额扣款。
- 当版 1988 公示 227 名六星一阶候选，HERO_LIST 逐项给出 256 重复碎片。2384 四名六星三阶候选各 512。用户批准参考 2248 的处理方式，六星一阶使用普通招募升星基线，三阶使用等级 70、六精通、潜力 7、四件 +25 的本地基线。官服同版直接取货状态待核。
- FIRST_PURCHASE 表第 3 条和事件 7908 支持 2384。原生 GetFirstPurchaseRewardOk 读取 firstPurchaseInfo 和 rewardItem 后展示邮件提示。首购资格和发放按本地积分订单持久化。[Phase36](../docs/phase36-shop.md)

### E44 补充：商城及邮箱实机反馈

- 12.4.1 `BuySystem.OnSelectHeroCancel` 的零选择值及 `SHOP_BUY_CANCEL=104` 对应取消后邮寄自选资格。`MyMailInfo.ParseMail` 按商品来源和奖励类型决定邮箱分栏。`ParseReward` 提供礼包领取后的内容列表。用户界面材料用于核对领取顺序。[Phase36](../docs/phase36-shop.md)
- 12.4.1 `ItemData.IsLimitedMaxCount` 和 `GAME_CONFIG.ITEM_QTY_LIMITED_LIST` 共同决定实际数量上限范围。普通标志和其他不限量道具不按静态表的原始数值分堆。[Phase36](../docs/phase36-shop.md)
- 12.4.1 `BUNDLE_EACH` 表定位 `F9888FAB24461CCA7AB30EBC5C312605.zip` 为 `shop_token_squad_940_2`。新增商城图 198 项均按现版资源索引校验和验证 HTTP，私有清单及报告留在 `research/private/12.4.1/bundle-each`。[Phase36](../docs/phase36-shop.md)
- v5 实机中，积分单品误用 `SendMailType.NotSelect_SendMail` 显示取消自选提示。按 12.4.1 结果处理与邮箱刷新分支纠正。支援池 1810 的普通卡片品质按获奖卡星级查组。标志快捷总菜单保留原版玩法解锁过滤。[Phase36 v5 复测](../docs/phase36-shop.md)
- v6 实机确认这些修复。首购回执证明英雄已领取。独立活动图 `event_first_purchase2` 通过目标版 `BUNDLE_EACH` 索引核对，首购和关联图合计补齐 684 个 ZIP，私有清单 1,014 个包逐一 HTTP 验证。[Phase36 首购与商品图片](../docs/phase36-shop.md#首购与商品图片)

## Phase37 战争五项

- Android 12.4.1 build 280093 的 text 包生成 62 个普通／终极剧情关卡和 323 个战争关卡定义。原版传参和回调确认通用开战／结算、扫荡、派驻、主题和多元宇宙的入口。四份当前登录样本确认派驻、贡献、主题、传奇及成就各自的状态结构。 [阶段证据与验证](../docs/phase37-war.md)
- 战争产物来自已有目标版静态表。次元 44 个贡献随机池复用现版公示，英雄目标刷新复用原版配置和 5 组静态权重。派遣挂机 181 条候选的概率字段全为零。隐藏剧情的现存列表样本无活动实例。尚需取得成功结算及真实发货证据。 [待补证清单](../docs/phase37-war.md)
- 手机日志确认多元宇宙传奇回到篇章后发送独立结算。目标版扫荡准备页的普通券请求也带零值隐藏券编号，次元界面读取同难度各地图的最佳星数。派遣挑战的 225 项定义与简中说明以及英雄形态表关联，存活和血量来自原版结算上报。主题使用体力和次元贡献领奖也已对上当版说明。 [阶段修订及剩余工作](../docs/phase37-war.md#手机反馈修订)
- 二次实机确认次元普通扫荡成功。12.4.1 客户端将主题奖励列表第二槽与豪华权益关联，并按对象分组读取传奇 `dynamicReward`。研究补差公式由 `EpicResearchData.GetQuickCompleteCash` 确认。 [手机第二轮修订](../docs/phase37-war.md#手机第二轮修订)
- 同版 MuMu 会话补齐派遣手打经验与挂机领取、次元目标碎片和隐藏券、主题首领奖及收藏发邮件、传奇挑战扫荡与普通篇章复打。现金商品已取得两项美元报价。完整权重、未满箱累计、支付权益交付及活动隐藏剧情仍需证据。 [官服补证结果](../docs/phase37-war.md#官服补证结果)
- 官服通用概率公示共 36,530 行，包含剧情箱 4010001／4020001 的 102／123 条候选与权重，以及次元目标刷新五组的 141 条权重。两项独立查询与总表逐行一致。另取得常驻成就单领、活动批领、队伍保存及既有养成事务的成功回包。 [逐笔复核结论](../docs/phase37-war.md#官服补证结果)
- 次元隐藏券的 1809 池在商城公示 1797240165，金币公示编号 1 与目标版静态金币值 0 和数量一致，共 69 项。特殊豪华包 194214 对应 17532、能力 11138 与六星死亡鸟。客户端确认豪华资格读取限时能力列表及追加领取回调。 [样本接入及本地规则](../docs/phase37-war.md#已确认并接入的规则)
- 派遣店 15 级和 26,444 槽商品逐行匹配公示分类 7 的 30 池。用户确认三次普通购买累加 50%；暴击增量参考用户观察，本地设置分布。隐藏剧情解锁、轮换、开房条件、积分和每日奖来自 12.4.1 静态表，32 个奖励池匹配公示。客户端房间字段、拼图合成及转换请求已核实，实机边界见阶段页。 [本轮实现及验收](../docs/phase37-war.md#本轮补齐)
- 12.4.1 商城目录以行动能力映射到主题各组和传奇，得到主题 17 个豪华商品及传奇两个额外包。能力 11068／11069 对应主题组 9／11 的开局条件。传奇 13607 的八枚徽章各 125,000 百万分权重，同版 2410 为 12 项物品自选。 [本轮实现及验收](../docs/phase37-war.md#本轮补齐)
- MuMu 第三轮反馈核对 `INVEN_TAB`、`REWARD_ATTRIBUTE`、`MyMailInfo.ParseMail`。类型 300 没有背包页签，奖励大类 300 标为发邮件，原版邮箱将附件 300 放入随机补给。派遣升级邮件来源为 110。剧情 `CombineStoryRewardOK` 同时应用获奖库存和碎片消耗，合成场景播放开箱动画并展示回包奖励。剧情池 4010001／4020001 的同号物品名是测试字符串，剧情界面标题另有对应中文键。旧档中三只库存箱分别按派遣补给和剧情内容礼物恢复。 [复测修订](../docs/phase37-war.md#mumu-实机反馈修订)
- 主题第 13 组 5300001 追加豪华奖 14009 关联 `ITEM_SAVINGTHEME` 的 `PowerSavingTheme9`。同版背包页签支持类型 800。使用请求回传主题 ID 与道具余量，已拥有主题列表由 Login2 和列表事务读取逗号分隔的字符串。阶段回归验证领取、使用、反复切换、重放和重启。 [复测修订](../docs/phase37-war.md#mumu-实机反馈修订)
- 用户在原版 12.4.1 MuMu 中复测确认派遣升级箱、妖精皇后省电背景和普通／终极剧情补给无问题，Phase37 按已验收范围收尾。 [阶段验收与后续事项](../docs/phase37-war.md)
- 用户确认传奇已通关篇章可直接补领额外奖。同版 `SceneDynamic.BuyGoodsOk` 与 `MyMailInfo.ParseReward` 都读取 `dynamicPlusRewardList`，邮箱还应用 `dynamicStoryInfo`、`newTermService` 和 `attachEmblemList`。本地走既有礼包取货流程，已激活旧档打开传奇时补发遗漏的奖励邮件。 [Phase37 战争五项](../docs/phase37-war.md#本轮补齐)
- 传奇旧档补领获用户 MuMu 实机确认。日志记录打开传奇和邮箱批领，隔离账号的 53 个待补篇章全部已结算，原通关次数逐项一致。新购买的水晶包和本地积分包均有 HTTP 回归。 [Phase37 战争五项](../docs/phase37-war.md#mumu-实机反馈修订)

## Phase39 世界首领碎片招募

- 原版实机普通、终极第 1 层的已保存结算分别发放暗夜比邻星碎片 ×5，随后本地 `UseItem` 命中处理器却无结果。12.4.1 `DirectHeroUpgradePopup.OnClickGetHero` 查初始形态和背包实例后调用 `PacketTransfer.UseItem`，成功回调转入 `HeroResult.MakeGotHero`。旧项目提供相同道具类型的二、三阶成功事务形状及特工成长回归。招募费用、角色模板和特工经验来自当前表。 [当版产物与复测](../docs/phase39-challenge.md#实机反馈暗夜比邻星碎片招募)

## Phase40 队伍、英雄与本轮交接

- 精英装备的 138 个英雄组、200 级升级和六个突破节点来自目标版 `HERO_ADDON`、`ADDON_LV_GRADE`、`ADDON_STAT`、`ADDON_SKILL`、`HERO_SKILL` 及配置表。普通 11→38 逐级费用与用户官服截图一致。连续突破依据当版 `ADDON_LV_MAXUP_DESC`，资源按实际尝试扣除。 [阶段记录与验收项](../docs/phase40-heroes-teams.md#精英装备)
- 当版 `RANKUP_COMPOSE` 有三条材料链，当前产物 `rift-stone-content.json.gz` SHA-256 为 `f3bc0f9ac143f3247abe54a42266088584c8717655659648bf6c50613b20ba9d`。原版世界首领按 `deckList.raidGID` 读取阵容所属组，代表选择回包分别更新英雄与特殊头像。 [队伍与原生高阶成长](../docs/phase40-heroes-teams.md#队伍与原生高阶成长)
- 制服收藏的 90 组和 353 件有效登记来自当版 `UNIFORM_COLLECTION`。直接登录和领用回调分别使用 `ccList` 及独立制服数组。已确认的常驻商品按目标版金币、材料与选书箱定义。包含退款值的 `hero-growth-content.json` SHA-256 为 `5358351ce89484eee864a8db05099717f08a9e26e4c6868bdae341a939d74be5`。 [关联改动与验收](../docs/phase40-heroes-teams.md#制服收藏与已完成的关联改动)

## Phase41–43 玩家账号、排名、联盟与好友、存档

- 12.4.1 账号设置的改名由 306 型道具处理。原版查找券 8002、商品 30500 及正式券 8001。设置发服务端的字段为 `srvPush`。神盾局等级表与 `GAME_CONFIG.ShieldLevelMax` 交叉确认上限 70，原版升阶文案确认提升体力容量并回满。全量静态嵌套奖励查到 70 条每日任务和 190 条答题经验候选，战斗未满级实收仍待证。 [阶段记录](../docs/phase41-player-account.md)
- 好友正文以原版 `Buddy` 操作名定位，列表、批量、查看资料、搜索键及删除计数来自当版客户端实际消费。两端关系以账号代次持久化。世界首领人气榜 3/4 类型从本地已结算对局提取上场和助阵，历史相对变化缺数据时用原版无先前排名哨兵。 [阶段记录](../docs/phase42-rank-friends.md)
- 联盟当版静态有 456 个联盟战斗行、706 行累计分奖励、12 位或档位排名奖励和 43 个接力数据项。旧训练样本的 21 个敌人原始分数与当版 `MOB_LIST.allianceScore` 精确一致，其他赛历和战斗缺口逐项记录。占领战原版静态给九个报名时间组选项，旧周样本提供截止时间和报名回显。 [阶段记录](../docs/phase42-alliance.md)
- 联盟支援的 170 个当版定义、每日次数、选择数量和客户端成功回调逐项互证。旧 `GetMyAllianceInfo` 成功样本给求援规则和已支援量，原版分别读取 `updateItemList`、`rewardList` 和 `srtMems`，取消同样消费已获材料增量。自动回归验证两个账号的库存、入账、跨日、重启及迟到重放。 [联盟支援](../docs/phase42-alliance.md#联盟支援)
- 神盾局存档当版常驻 35 组，原版 `GetCollectionInfo` 成功记录返回相同组数量。主题任务 340401 与次元 450115 有当版扫荡掉落正例，450115 原样本是重复无隐藏券。原版区分逐场掉落与外层数量、积分。活动标志 564 行在两个地区，全球版 `CheckServiceCountry` 选择 0；同版 `SyncData` 的五份非空状态核对 `ctInfo` 行结构，本地原样式记录获取历史并支持年度奖励。 [阶段记录](../docs/phase43-shield-archive.md)
- 新关系和占领战报名以增量迁移接入。已有实际游玩档的独立 SQLite 在线副本通过升级前备份逐表相等、关停后再启动和外键检查，未接替现用服务。 [接续交接](../docs/handoff-2026-12-20-phase41-43.md)

## Phase44 对战三项

- 时间线扫描 21 个原版业务名，214 条当版、4,076 条旧版成功记录。旧版找到 9 次匹配、4 次开战、4 次结算，204 条对手详情的支援组与已保存阵容引用一致。当版六联赛和 111 条奖励定义提供现行静态门槛。 [时间线战斗](../docs/phase44-timeline.md)
- 彼界第 24 季由当版同步日期及 `WARZONE_PASS` 交叉确认。练习回调读取双方真实阵容；名单分别消费 `buddyList`、`allianceMemberList`。旧版 17 条商品成功回包只支持历史场地的增益对照。 [彼界战斗](../docs/phase44-otherworld.md)
- 团队战五队、预设及隐藏队在六份当版登录中互证。原版指南确认超时裁决，`StartTeamBattleArenaOK` 直接进入竞技场关卡。成功实赛事务及赛季运作数据仍待补。 [团队战竞技场](../docs/phase44-team-battle-arena.md)
- 旧项目运行时第 2 版时间线目录含 166 套脱敏完整对手，逐个用原始三英雄对象和 12.4.1 基本资源引用交叉验证。另确认三次重匹的实际金币扣款以及四笔独立结算。私有位置和脱敏重跑材料见阶段页。 [时间线二次复查](../docs/phase44-timeline.md#旧项目逐笔复查)

## Phase46 本地实战与账号进度

- 新增玩法经济均记录用户批准的本地口径，包括时间线补次、周期奖、联盟三组轮换及占领战配对、单场战斗奖励、合作点、神盾局体力经验、档案与概率池。真实旧档、空库和人工非空夹具核对三项增量迁移及备份恢复。 [确认规则](../docs/phase41-44-local-rule-proposals.md#用户确认) · [阶段交接](../docs/handoff-2026-12-20-phase46.md)

## Phase49 E17 验收档

- E17 两份同版登录玩法快照均有 12 个主题任务章节，10 个有完成标记。旧模板漏导主题任务和两类向导展示记录。修复前后 SQLite 备份、146 项账号与关卡回归、4 项导入回归及原版待验项目已登记。后台样式已获用户确认。 [E17 修复及恢复点](../docs/phase49-main-account-repair.md)

## Phase50 游戏商城、道具与 GM 概率

- 目标商城原始 4,666 条，按同版发货、资格、显示字段和时段对照。旧版神器成功交易用于核对扣费、十连结果及附件类型。同版商品文字和定义用于核对候选、数量及可辨识的保证槽，旧数据未作为当版权重照搬。来源、重建及结果按本机阶段账本保留。 [Phase50 游戏商城](../docs/phase50-shop-items-config.md#游戏商城)
- 随机补给 13670、13671 可逐项对回当版两份一致的公示基线。缺表、候选与数量齐全且可交付的池按用户确认用精确等权。普通商品、物品和各玩法经原来的实际抽样入口使用 GM 配置。 [自动回归与边界](../docs/phase50-shop-items-config.md)

## Phase 52 奖励与商城证据

- Android 12.4.1 build 280093，静态补丁 20261216，商城源版本 1796814979。Phase52 以 a2bcd8e 为代码基线，数据库结构头仍为 20261220135218_FriendPointGifts。
- 当版 HERO_LIST、HERO_POTENTIAL 和自然升阶保存路径共同确定新增池用潜力 6／12、装备 +25／+30，四阶退款为 640。既有三阶首购等按已确认的潜力 7 规则。友方的统一 512 仅参考比较。退款为零的原生包和 1565 单独待核。
- 1987 普通与 1988 保证池逐行匹配官方公示。PICK_ADVANTAGE、PICK_ADVANTAGE_ITEM、原版工具提示和计数解析核实商品入口、累计门槛、实际中奖清零。接力使用同版步骤表和 rgl 投影，历史商品保持当时日期。
- ACTION_ABILITY、ITEM_PACKAGE、TERM_GOODS_REBUY_BONUS 与当版 50401–50404 说明给出期限、每日奖励和续期附赠。首领奖励余额、换日和 UI 待设备核对。未核实条件和其他能力见阶段页。
- 类型材料使用同版 CONVERT 的 40 条定义，当版回调读取 useConvertItemList.count。AllCombineISO8 和 MakeEmblem 使用同版业务字段，AutoComposeUru 为同类乌鲁的既有命令。
- 594 项证据的本机 CSV 索引见 research/private/offline-review-12.4.1；可执行覆盖与未完事项见 [Phase 52 阶段页](../docs/phase52-commerce-rewards.md)。原版和自然结果分别登记。

## Phase 53 任务与长期运营

- Android 12.4.1 build 280093、20261216 补丁，使用 `ACHIEVEMENTS`、`ACHIEVEMENT_LEVEL`、签到和答题规则、向导与学院及通行证相关表。原版计时调用、窗口样本和本机业务对照在原计划内登记。
- 常规周成就客户端走 `TimerManager.GetWeeklyRemainTimeString`，Login 与 RenewData 的 `nextWeeklyResetTime` 是周五 01:00 UTC。月签用 15:00 UTC、来源 10 和七天邮件期限。签到第 7 日的 1091 邮件池由当版概率公示确认。
- 学院已证实阶段扣分路径和奖励，槽生成、刷新及已达档角色补偿待证。未来、每周通行证采用同版窗口，独立保留以后轮换、每日任务积分映射和巨型首领依赖。 [Phase53 阶段页](../docs/phase53-tasks-and-passes.md)

## Phase 54 挑战与特殊战斗

- Android 12.4.1 build 280093、20261216 补丁。巨型首领的 `COOP_ULTIMATE`、奖励及关卡表确认 84 个入口、1,189 个奖励定义和 51 个限额。六份同版 RenewData 确认 `wrmpi` 和星期；真实房间、开战和结算留待独立证据。
- 世界活动的 28 个窗口在目标和旧版表一致。目标 7 个和旧版 40 个原版登录时点都能对回具体窗口。活动队伍、世界邮件来源和真实参战交易待补。
- 未来通行证的影域普通型 23 与裂缝型 61、丧尸生存常规成就类型 256，均有当版规则和实际本地结算回归。世界首领满血条件由原版 `totalRemainHP` 和目标里程碑确认。奥秘征服的法尔廷之魂有实际材料回归。[Phase54 阶段页](../docs/phase54-challenges-and-special-battles.md)

## Phase55 对战与联盟

- 原版自动结算的扫荡券实际消耗、客户端回包字段和 20261216 关卡表交叉核实。时间线新增三个状态读取入口，联盟占领战以真实账号驻防结算和原版档位证据为准。阶段定向 Release 7/7。[Phase55 阶段页](../docs/phase55-pvp-and-alliance.md)

## Phase56 活动系统

- 目标版 Login 和 RenewData 证明 9652、9663 的窗口、类型、事件值及组号。9652 当期持续 21 天，终极以上活动文案与 5–70 场档位、包 2258／2340 的基础奖励对应。
- Phase37 同版后续样本第 67 包证明完成任务立即推英雄追击战里程碑，第 73 包使用 `eNo=9663` 批领两枚骰子。ITEM 440 类型 601、原始 maxStack 为 0，回包显示两枚同栈。9644 从类型 21 和组 922 对回 447 标志及五个商品，任务期与兑换期相差三天。[Phase56 阶段页](../docs/phase56-timed-activities.md)


### Phase54 追加 · 原版单人房间

早期联测使用独立房间服务。沿用当版关卡、费用、奖励和限额。本地概率及轮换采用用户确认方案，档案 10340002 按每胜独立 10%，原表为 0。

当版客户端 SceneCoopUltimateReady.SetBonusHeroInfo 用难度的 synergeTier、synergeGrade、synergeLevel 和英雄制服显示卡片。二阶没有对应形态的英雄会出现空位。原版用户复验修正成功。FinishCoopUltimateOk 和 ShowRewardRoutine 确认奖励次数逐轮递减。两次胜利分别核对一轮和两轮的道具及金币增量。

C# 内置房间版按旧版已实测的启动消息补齐保留字段。MuMu 12.4.1 在独立存档实测 410313 建房、开战、胜利结算；五轮回执与 SQLite 中的 14 种道具数量、79,262 金币及扣除一致。C# 传输、第二阶段、超时与重启回执另有分层自动结果。[联测与边界](../docs/giant-boss-solo.md)
