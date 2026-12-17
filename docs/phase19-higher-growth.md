# Phase19：潜力、阶级与等级上限

2026-12-16。接续Phase18；本页区分后端完成、自动验证与原版客户端实机验收。

## 本批接入

| 操作 | 已实现行为 |
|---|---|
| `OpenHeroPotential` | 首/二/三潜力开发，读取当前英雄及已经取得的搜索点，开发后重置本次搜索点；不生成搜索点 |
| `UpgradeHeroPotential` | 按当前材料积分、金币与概率计算；成功提高pg/mLv，失败保留一半积分；支持同物品历史多堆按实际ISN扣除 |
| `PHUseHeroMap` | 使用当前阶段生体数据/材料经验，识别自身生体数据加成，按当前状态表逐级扣经验，达到当前上限后停止 |
| `UpgradeHeroTier` | 普通T1→T2、T2→T3；当前材料/金币消耗、保留技能等级和制服实例身份、替换英雄ID、更新队伍及代表英雄，累加Agent成长 |

三潜力的运行数据分别来自当前6/12/18级上限，不使用旧版“只存在首/二潜力”的范围。第三潜力当前仅6个英雄组存在，不向其他英雄臆造条目。

写入继续使用账号事务、锁与`HeroGrowthReceipts`，资源、角色、回执一起提交。无新增数据库表；扩充既有Down→Up回收操作类型，不删除已有回执或历史多堆。不会更新已有账号的派遣进度、任务或psp以便通过测试。

## 当前版本依据

- 目标12.4.1 `HERO_LIST`、`HERO_TIER_UP`、`HERO_POTENTIAL`、`HERO_STATUS`、`LEVELUP_MATERIAL_EXP`、`GAME_CONFIG`和`ITEM`。
- 7989英雄形态、517阶级材料规则、2628潜力行、5600状态经验行、36种阶段/成长类型/材料经验映射；首/二/三潜力分别294/138/6组。
- 目标bundle SHA256：`623ff9bfa989b678086c1865f1ecafa50a8cf32b7991ca282919ee1e5dbad0a7`。
- 运行产物SHA256：`8b63a4e05441ac028de1b72ddee1c6443d1ad617f268f258d1346833090ffa48`。独立重建逐字节相同，公开摘要位于`research/higher-growth-content-12.4.1.json`。
- 当前发送函数`PacketTransfer.UpgradeHeroTier`（0x2192108）、`OpenHeroPotential`（0x21b7ad4）、`UpgradeHeroPotential`（0x21b7f2c）、`PHUseHeroMap`（0x21b8410）。Tier回包hero为对象，潜力/等级hero为数组；强化读取item/upgradeRet。
- 当前`CheckPotentialOpen`（0x1e5ea0c）、`CheckTier4PotentialOpen`（0x1e5ec90）、`CheckPotential3rdOpen`（0x1e5edec）分别核对前置。第三潜力明确要求T4、80级、pg12、相应配置行及足够搜索点，没有擅加任务领奖。
- 机制复用旧`hero_potential_transaction.py`、`hero_potential_enhance_transaction.py`、`hero_level_transaction.py`、`hero_tier_transaction.py`；旧invalid、固定最大记录数、单堆限制和旧目录校验未搬入。

离线重建（不会操作账号；覆盖前先备份已有产物）：

```powershell
. ./tools/Use-ProjectCache.ps1
./.local/content-venv/Scripts/python.exe tools/extract_higher_growth_content.py --bundle gamefiles/12.4.1/patches/20261216/text --output content/12.4.1/higher-growth-content.json
```

## 验证

- 当前全量 **119项.NET、26项Python通过**，Release构建0警告/错误，EF模型与迁移一致。
- 182份公开文件独立导出（不含原始游戏资产/账号库/私有证据）从本地依赖缓存还原，Release构建0警告/错误、119项.NET通过。
- 新增20项.NET：三潜力开发/强化、三阶段经验、失败保留积分、重复请求不重抽、跨ISN多堆、T2/T3身份/技能/队伍继承、事务失败整体回滚、账号隔离、并发重试、重置备份、旧回执Down→Up。
- 加密multipart HTTP完整流程：T1六星→T2→开发潜力→五次潜力强化与相应等级提升→70级T3→宿主重建→Login/旧请求重放。纯测试夹具提供初始资源和psp，未写任何真实账号。
- 4项新Python测试覆盖新英雄/全部三段潜力、第三潜力经验字段、目录重复/缺失和后继一致性。
- 私有日志/TRX：`.local/higher-growth-20261216/`。原版客户端实机仍待集中验收，不把HTTP测试当作实机通过。

## 尚未接入与证据边界

1. **探索点真实产出**：开发使用已存的psp；世界首领等产出路径还未接入。账号未完成搜索时不会被后台悄悄补满。
2. **T4最终晋升及折扣**：当前客户端`CheckTier4Evolution`（0x1e5f3f8）读取`MyTier4DiscountInfo`，不能把旧全价方案直接称为完整当前T4。静态材料行已提取，折扣/高阶技能/觉醒/超越仍后续处理。
3. **原生高阶角色低等级、潜力券及材料型高级技能**：不在本批完成声明内。现有普通技能模块继续保留，未扩大为高级技能已可用。
4. **经验溢出**：PHUseHeroMap沿用旧项目最终实现——达到当前mLv丢弃溢出，不跨潜力阶段；不扣额外金币。缺当前官服实耗及跨上限回包样本，已明确留档；没有借此添加拒绝跨上限的旧限制。
5. 后台资源即时刷新仍按用户要求后排。

## 下一模块已由用户确认

优先补齐**至派遣4-2的真实游玩流程**，让当前账号自然解锁类型、ISO-8、乌鲁、特殊装备和神器页签，不写假通关，不把成就领奖当作替代。先核对旧派遣流程和当前关卡/结算配置，再成批实现开始、战斗结算、实际奖励、进度、回执和持久化，最后统一实机。

时间/体力循环、广泛任务领奖、其余剧情及材料来源仍后排。此顺序不会把“真实通关”缩成直接修改后台进度。

## 版本与恢复

本批修改前备份`.local/higher-growth-20261216/before/`，开发计划在现有`.planning/2026-12-12-mff-rebuild-preparation/`三文件。没有改真实运行库、重启用户服务、操作模拟器或切换VPN/代理。GitHub再次只读探测仍超时；本地提交完成后记录SHA，不宣称远端更新或云端CI成功。


## 最新同步与暂停状态

用户自行开启VPN后，Git直连仍被重置；单次Git命令使用系统已经配置的本地代理后，087c9e4及f26b048已成功推送，远端main的完整SHA与f26b048800bfda97311447e9189965a355cbcccc一致。没有更改系统代理、VPN或仓库网络配置。上文超时记录是此前历史状态。

用户指出潜力开发券尚未实现，当前无法进行本轮实机验收；保留待验状态，不将自动通过等同实机。按用户最新要求，暂停派遣及其他新增开发，等待其重新考虑后续计划。


## 2026-12-17 后续状态覆盖

当前优先Phase23/24养成反馈，派遣继续暂停。材料型高级技能已接入当前版本数据与完整事务，RenewData材料页签标志已修；132个当前动画资源已取得并接入。以上仅自动验证与资源传输通过，实际游戏播放/材料UI集中验收未完成。上文“材料型高级技能未实现”及派遣下一步是历史状态，详见[最新阶段记录](phase24-growth-fixes-2026-12-17.md)。
