# 静态内容目录与状态分层

本目录约定让玩法服务、网页 GM 和后续管理工具共享带版本与来源的定义；静态定义不承载玩家进度。

## 四类资料

| 类别 | 当前路径 | 用途与写入边界 |
|---|---|---|
| 原始研究资料 | `gamefiles/<client-version>/`、`research/private/<client-version>/` | 客户端资源、解码样本、研究输出及其来源证据。原始抓包/存档保持私有，不复制进公开运行配置。 |
| 结构化静态索引 | `content/<client-version>/*-index.json[.gz]`，说明放在 `docs/item-reference/` | 可重复生成、可搜索、记录版本/来源哈希/字段语义。给 GM 与业务模块读取；本身不授予物品、不推进账号。 |
| 运行时内容配置 | `content/12.4.1/story-content.json`、`skill-content.json`、`hero-growth-content.json`、响应形状等 | 已验证的业务规则和响应模板，由玩法服务按功能读取；不得混入账号进度或未经验证的静态推测。 |
| 玩家持久化状态 | `runtime/` SQLite 数据库及既有账号持久化片段 | 账号隔离的货币、英雄、背包、剧情进度与回执。仅由账号/玩法事务修改；结构化目录不能替代此状态。 |

`content/12.4.1/item-index.json.gz` 是本轮首先闭合的统一目录。它以确定性gzip JSON完整记录当前客户端ITEM、ITEM_PACKAGE、STRING与简体中文本地化资料；后续角色、装备词条、卡片实例和其他领域按实际开发需要增加同样带来源的索引，不要求一次研究完所有字段。

## 物品目录来源

- 当前静态值：`gamefiles/12.4.1/patches/20261216/text` 中的 `ITEM`、`ITEM_PACKAGE`、`STRING`。
- 中文显示值：同版本 `localization_zh_cn` 中的 `Localization_zh_cn`。
- `ITEM_TYPE` 枚举：`research/private/12.4.1/il2cpp/dump.cs`，来自当前版本 IL2CPP 元数据。
- 字段解释与查阅布局参考 `F:/Codex/openmff/work/item_reference/` 的12.2.0历史资料。旧表行值、数目、哈希、名称及业务可用状态均不充当12.4.1事实；当前目录保留字段语义来源版本，未确认处明确标未知或类型专用。
- 索引输出与全部来源SHA-256记录在 `content/12.4.1/item-index.json.gz` 的 `source` 字段。可离线重建，不需要官服或VPN。

## 现有资料复用入口

| 领域 | 旧项目可复用入口（F:/Codex/openmff/work） | 当前12.4.1入口及缺口 |
|---|---|---|
| 物品/礼包 | `item_reference/`、`extract_item_catalog.py`、`analyze_item_packages.py` | `item-index.json.gz`已包含全部当前ITEM/ITEM_PACKAGE及中文来源；玩法使用、奖励随机与选择语义按模块继续验证。 |
| 角色/基础成长 | `extract_hero_rank_mastery_catalog.py`、`extract_hero_tier_catalog.py`、`extract_additional_hero_catalog.py` | `hero-growth-content.json`和`research/hero-growth-content-12.4.1.json`记录本阶段T1范围、费用和来源；高阶原生机制不外推。 |
| 角色装备/特殊装备 | `extract_hero_equipment_catalog.py`、`item_reference/CTP与特殊装备专项路线.zh-CN.md` | ITEM中已有静态装备定义；当前基础自动装备在成长内容配置内。完整强化、随机属性和实例构造尚需领域接线。 |
| 漫画卡 | `comic_card_system_contract_matrix.md`、`extract_card_random_option_evidence.py`、`card_random_option_recovery.md` | ITEM中已有卡片定义。`CARD_LIST`、`CARD_QUALITY`、`CARD_AVAILABLE_ABILITY`、`RANDOM_OPTION`及随机属性语义在卡片模块推进时核对12.4.1。 |
| ISO-8 | `extract_iso8_catalog.py`、`decompiled_iso8_inventory_rules.txt`、`decompiled_iso8_cost.txt` | 当前ITEM定义可查；`ISO8_ENCHANT_*`、套装/槽位/配置与实例字段在对应模块推进时核对，旧概率/费用不直接迁移。 |

这些旧文件已定位，尚未在本轮重新验证其所有字段。后续同一领域应从这些入口续接，并将新发现补入版本化索引或所属业务配置；不重新扫描全部原始资料。

## 999增量语义修复

目标12.4.1 IsLimitedMaxCount函数已核对999哨兵，InventoryChanges.Add不再按999分堆；原始索引不改。已有多堆/实例/回执原样保留，详见[专项记录](stack-semantics-2026-12-16.md)。

## 字段语义审阅规则

- 每行原始值均以版本化客户端静态资源为准；枚举名称必须来自对应版本枚举。
- `name_source_key` 指明精确本地化键或装备变体使用的基名；空说明表示当前中文资源没有精确键，不猜译。
- `maxStackCount` 是原始字段，不普遍等于玩家总持有上限。`stack_semantics` 与 `effective_quantity_limit` 记录当前已证解释；未知时保留原值并标注未知。
- `grade`、`sellPrice`、`useValue`、`option1/2`、`itemGroup`、`equip_hero`、`abilities` 和礼包奖励字段按类型解释；不得跨类别泛化。
- `admin_stack_grant_supported` 仅表示可以用普通堆叠背包账本管理，不表示游戏内使用逻辑已实现。装备、卡片、制服、英雄、徽章等实例/领域状态须等待其领域构造和持久化路径。
- `admin_stack_grant_supported` 与 `admin_grant_mode` 是服务端管理工具根据类型语义导出的能力提示，不是客户端原始字段；后台写入服务会再次校验，后续按领域实现逐步扩展。
- `backend_status_12_2_reference` 是旧版实现研究备注，不是当前服务器状态，不作为GM发放权限或玩法完成判定。

详细的物品字段/类别矩阵见 [物品资料说明](item-reference/README.zh-CN.md)。GM行为见 [基础GM后台](phase14-gm.md)。


## Phase18当前配置
`equipment-content.json`覆盖当前普通装备路径/费用/EP/属性分布及GAME_CONFIG自动批次，`hero-type-content.json`覆盖类型强化/券及已核对的原版解锁常量。两者均来自当前12.4.1 text并可独立重建，摘要见research/equipment-content-12.4.1.json。固定旧数量、单一全局装备等级值不能替代实际英雄路径。
