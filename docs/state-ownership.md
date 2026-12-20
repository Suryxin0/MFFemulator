# 状态归属与渐进演进

## Phase38 增量

- ge、gmaxE、gbp 等仍由余额表持有。energyRecovery.next 为体力恢复期限，时间来自账号事务的 TimeProvider。满时不累积，展示字段 ugi.geCTime 及 energyChargeTime 随投影计算。旧 geCTime 不用作补发凭证。
- 助燃点自然恢复由 burningRecovery.last 记录当前间隔起点，按版本配置结算。gbplrt 从当前起点投影，旧值不追溯。战斗开战或扫荡时，体力、助燃点、票券与回执同一事务。次元目标刷新先应用本次活动再生成变更回包，末尾不会再次累计。
- 物品编号是版本定义，ISN 是账号内实例。inventorySerial.last 只递增并保留扩展字段。旧普通剧情箱转换、普通堆合并不改历史回执。商品中的 paidContents、shopChoices 已快照，已抽礼物保存结果，未抽随机邮件只持有池号。配置不写玩家库。
- IAccountReceiptStore 原样复用同一账号写事务和回执表。金币事件只在本次事务内累计，主题进度在成功保存前处理。GM 管理操作核对账号和表单代次并写审计记录。迁移与故障回退见 [Phase38](phase38-review.md)。

更新于2026-12-16，服务于已确认的本机私服目标，不改变原版玩法规则。

Phase13更新：普通召唤/芯片/升阶/精通新增HeroGrowthReceipts独立存储，和账号资源/角色/ARO同事务提交，按账号代次与请求身份查单条，不清历史。队伍与技能回执保持既有存储。背包已出现剧情与成长两个实际调用方，InventoryChanges共用增减/耗尽和实例水位inventorySerial；它不负责随机属性和玩法回执。ARO保存为明确进度片段，新模板与新导入使用各自源数据，兼容响应不覆盖已存值。下文仅剧情发放/技能扣金币的描述保留为Phase12历史时点。

| 类别 | 当前权威来源 | 读取与变更原则 |
| --- | --- | --- |
| 账号身份、代次、当前选择及会话 | SQLite账号/服务状态/会话表 | 请求以持久化会话绑定账号，选择只影响下次登录，重置递增代次 |
| 货币、角色、物品 | SQLite Balances、Characters、Items | 玩法和回执经同一事务提交；协议余额和角色列表由实际状态投影 |
| 通关记录 | Progress.stagePlayInfo.stageClearInfo | 客户端重登解锁读取id/cc/br；首次领奖记录不能替代通关次数 |
| 剧情首通领奖和兼容进度 | Progress.story.themeInfo | 结算只在首次发奖；旧M3缺少通关条目时从成功回执补缺，不补发奖励 |
| 剧情战斗和开始/结算回执 | StoryRuns、StoryStarts | 按账号/代次/gameKey或开始签名读取单场，和玩法状态同事务提交，不自动裁剪 |
| 队伍、技能与回执 | accountInfo、Characters.DetailsJson及对应回执片段 | 队伍/技能回执复用既有语义，迟到重试不得覆盖较新状态 |
| 静态规则及版本化协议形状 | content/12.4.1及来源哈希 | 数据驱动加载；未经核实的兼容字段记录范围，不冒充已实现玩法 |
| 原始证据及实验 | research/private、.local | 不作为运行数据库；运行不依赖个人存档、游戏安装资源或旧项目目录 |

当前 JSON 是明确用途的混合模型，不为去除 JSON 全面拆表。迁移前2026-12-16本机只读观测：验收库131072字节，story片段60507字节/10场，teamReceipts6088字节/7条，skillReceipts2478字节/3条。此为历史时点测量，不是容量上限或游戏限制。

已将独立增长的剧情战斗和回执迁到独立表；单场仍以完整JSON保存，不加载全部历史。旧库存档自动备份后原子转换，结构Down可回填。真实验收库副本story降至709字节，10场历史及资源保持；原运行库尚未升级，下次启动自动转换。详见[迁移与恢复](story-storage-migration.md)。队伍/技能回执保持原状，没有语义依据时不删除回执，也不改变重试窗口。

背包发放目前由剧情使用，技能路径仅扣金币，未出现第二个真实背包调用方。材料技能/道具消费落地时，以旧项目 inventory_ledger 的实际语义为依据提取共用增减和结果，再按需求迁移；不先建万能奖励服务。版本化 JSON 的协议字段逐步留在 Server 适配中，新增用例优先返回有类型的业务结果，已验收模块只在改动涉及到时整理。

每次结构演进必须验证空库、已存在账号和会话、重置代次、原回执重放、迁移中途失败和备份恢复。现有迁移升级与备份测试继续保留；`PersistenceModelTests` 和CI额外检查模型快照一致性，不能替代已有存档的迁移验证。


## Phase18新增养成
装备与类型强化继续以Characters.DetailsJson为权威，货币/材料走现有Balances/Items；回执复用HeroGrowthReceipts。派遣标签锁仍取stagePlayInfo.stageClearInfo，单英雄潜力取该英雄状态，不存在任务领取即解锁的替代映射。新模块不会写入假的关卡记录，详见phase18-hero-development.md。


## Phase22补充
- CurrencyChanges统一checked余额运算及当前ugi投影，但不拥有“金币不足是否拒绝”等玩法规则；本批保持客户端前置判断。
- HeroIdentityChanges在基础升星/高阶晋升时同步当前队伍及代表英雄引用，不改历史回执或制服实例身份。
- NormalizeLegacyGrowthReceipts作为新增迁移处理已应用旧迁移后的遗留JSON；相同记录归一，冲突/未知值保留。原迁移不继续扩改，技能/队伍回执仍为有意保留的技术债。
- 人工开发起点位于独立、带development-scenarios.json标记的测试库，来源、目录和初始快照哈希明确记录；不得合并回自然游玩存档。服务运行期间持有共享文件锁，工具不能恢复覆盖正在运行的测试库。
- 当前客户端cKey来源为启动后浮点时间，并非全局唯一ID；原回执键和旧回包暂不改。服务器状态不被迟到回执覆写已有回归，客户端是否消费旧状态回退仍待专门实机。

## Phase26：道具入口与事务

`UseItem` 由 Server 的 `ItemUseDispatcher` 集中分派。它不是通用扣除器：由 ISO‑8、基础英雄、潜力、晋升或类型领域确认实际账号实例与效果，扣券和写回执保持同事务。新增券和觉醒使用既有 `HeroGrowthReceipts`，不用更改数据库结构。见[本批交接](phase26-hero-closure.md)。
