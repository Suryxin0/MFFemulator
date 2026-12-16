# 12.4.1 物品静态目录

本目录由当前12.4.1客户端text与简体中文本地化资源重建。静态目录供网页搜索、开发研究和后续模块共用；它不是玩家背包，也不等于运行时玩法配置。

## 当前资料规模

- ITEM：47,747 条，131 个实际类型。
- 中文名称：47,747 条全覆盖；其中 15,587 条使用自身精确键，32,160 条使用当前本地化中的关联基名。
- 精确中文说明：4,306 条。
- 主动道具、礼包与主题：5,983 条，其中中文名称覆盖 5,983 条。
- ITEM_PACKAGE：3,348 个，奖励明细 14,745 行；静态确定性礼包 1,518 个。

## 来源与版本

- ITEM、ITEM_PACKAGE、STRING：当前12.4.1 `text` bundle；文件SHA-256记在 `item-index.json.gz`。
- 名称与说明：当前12.4.1 `localization_zh_cn` bundle；其SHA-256也记在索引中。
- 类型枚举：当前12.4.1 IL2CPP `dump.cs`；路径和SHA-256记在索引中。
- `F:/Codex/openmff/work/item_reference/` 的Excel/Markdown是12.2.0历史研究输入，只复用字段语义假设和查阅结构；不得用其静态行值覆盖本索引。

## 使用边界

- 结构化静态索引为项目根目录下的 `content/12.4.1/item-index.json.gz`；后台和开发工具读取它。
- 玩家持久化库存仍以账号数据库中的背包账本为准；该索引不会写入或替代玩家状态。
- `可静态解析` 不等于 `生产已开放`。随机概率、隐藏阈值和服务端动态规则未闭合时保持关闭。
- `maxStackCount=1` 的对象必须由所属领域提供实例 materializer，不能用空属性通用行代替。
- `maxStackCount` 和 `sellPrice` 是 ITEM 原始字段，不对每种类型都有同一语义。资料同时给出有效规则；货币 type 600 的两个字段明确标为不适用。
- `grade`、`useValue`、`option1/2`、`itemGroup`、`equip_hero` 和 `abilities` 也都是类型专用原始字段；不能跨类型套用一种解释。
- `backend_status_12_2_reference` 仅描述旧12.2实现研究状态，不代表12.4.1当前业务是否完成；业务入口应由各领域配置和测试独立决定。

## 分卷

- [物品类型与后端状态](types.zh-CN.md)
- [主动道具 300–316](active-300-316.zh-CN.md)
- [主动道具 317–335](active-317-335.zh-CN.md)
- [主动道具 336–365](active-336-365.zh-CN.md)
- [礼包 400–403](active-400-403.zh-CN.md)
- [主题 800–801](active-800-801.zh-CN.md)
- [礼包与奖励说明](packages.zh-CN.md)

## 证据

- 客户端版本：12.4.1。
- text bundle SHA-256：`623ff9bfa989b678086c1865f1ecafa50a8cf32b7991ca282919ee1e5dbad0a7`。
- 名称只使用当前中文本地化表：普通物品取自身 `ITEM_<ID>`；装备等级/品质变体取同槽位 xx00 基名，并在名称来源键字段标明。
- 说明仅使用自身 `ITEM_DESC_<ID>` 精确键；没有精确说明的单元格保持空白。
- 重建命令见项目 `docs/item-reference/README.zh-CN.md` 的来源段及 `docs/phase14-gm.md`。
