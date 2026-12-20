# Phase41 玩家账号

目标为 Android 12.4.1 build 280093。基线为 `e0df4dc`。神盾局等级采用账号的 `accountInfo.sLv/sExp`。特工强化的 `aro` 和神盾局存档收藏各有独立状态。

| 原版入口 | 当前实现与证据 |
| --- | --- |
| 设置中的游戏名称 | `ConfigUIAccountPanel` 有名称变更和购券。`GAME_CONFIG.CODENAME_CHANGE_NEWACCOUNT=8002` 是初始账号自带的新特工券，原版优先查找这张券，再回落到类型 306。`CODENAME_CHANGE_GOODS=30500` 是缺券时用 500 水晶购买正式名称变更券 8001 的商品。两条路径提交 `UseItem`，参数 `isn`、`itemType=306`、Base64 UTF-8 `nick`。`UseItemOk` 读取 `itemtype/isn/itemQty` 更新道具，确认弹窗使用当前输入框的名称。 |
| 代表和账号资料 | 复用 Phase40 的代表英雄、独立制服和头像保存。登录读取本地已改的名称，缺少本地名称时使用现有 `Agent{账号编号}` 显示。已导入的同名历史字段保留原值。好友与已有排行榜可从 `PlayerProfile` 查询同一名称。 |
| 偏好设置 | 原版 `ConfigUI` 的服务端设置路径只发送 `SaveOption` 中的 `srvPush`。根据已绑定的本地账号持久化布尔值。画质、音量、帧率、战斗操控和辅助功能等由原版设备侧选项处理。聊天登录名称开关对应 `CachePlayerPrefs` 的 `LOGIN_CHAT_NICK_NAME` 布尔值。运营方的推送投递、平台账号绑定、渠道登录和云端换号仍属外部功能。 |
| 神盾局经验 | 固定奖励 `REWARD_TYPE.SHIELDEXP=999`、`value=0` 按奖励数量在账号事务内应用。已接每日成就实际领取，以及获准的成功手打和扫荡体力经验。逐级消耗当前级门槛，跨级提高体力容量，回满体力并保留已拥有的超额体力。登录与 `GetAchievementList` 从同一已存值回显。`GetShieldLevelUpInfo` 实际回调 `OnGetGoodsListOk`，复用当前商品目录读取。 |

## 神盾局规则与证据

- 运行来源为 20261216 的 12.4.1 text 包，SHA-256 为 `623ff9bfa989b678086c1865f1ecafa50a8cf32b7991ca282919ee1e5dbad0a7`。`tools/extract_shield_level_content.py` 从 `SHIELD_LEVEL` 和 `GAME_CONFIG.ShieldLevelMax` 生成格式 1 的 `shield-level-content.json`。两次产物一致，SHA-256 为 `311e3f158ffbcb38cfa83c92fed8cb431819c2cbaca8703e23a49f604abc907f`。旧项目 `source/com.netmarble.mherosgb/files/bundle/text` 中 `SHIELD_LEVEL` 的 100 行与目标版相同，两个版本运行上限均为 70。
- `MyData.get_ShieldMaxExp` 取当前等级的 `SHIELD_LEVEL.EXP` 作为进度上限。1 级门槛 405、基础体力上限 40，70 级基础体力上限 120。简中、英语的 `LB_SHIELDEFF_ENERGY` 与 `LB_SHIELDEFF_ENERGY_REFILL` 都明确显示容量提升和全部恢复。同表规定 1、5、10 级解锁编队组，60、62、64、67、70 级解锁乌鲁槽。原版 `MyData.set_ShieldLevel` 会重读乌鲁槽位数。服务器存等级后由原版及已有使用等级的玩法沿实际等级判断，无额外解锁清单写入。
- 同版保留的 2 条 `FinishStages` 和 7 条 `UseItem` 成功响应含 `sLv/sExp/addShieldExp`，都来自等级 70，两种经验字段均为 0。旧 `FinishAlliancePve` 有账户级 `sLv/sExp`，其 `pgld` 内同名字段是联盟成长。筛检已保存的 214 条同版和 3,014 条旧版成功响应，均未取得未满级的正向战斗账号经验。已核对旧项目账号处理、关卡清单、剧情 `STORY_EXP`、次元和派遣数据。`STORY_EXP` 是英雄经验，`DISPATCH_LEVEL` 是派遣等级经验。
- `tools/extract_daily_achievement_content.py` 从同版 `ACHIEVEMENTS` 导出全部 71 条启用的 `DAY=1` 定义，双次产物一致，SHA-256 为 `ae991956f29254928881714284bc716bd6726089fb6407d047cb48cce160479d`。分组 1001、1004–1009 的 70 项奖励神盾局经验，47 项为 420、17 项为 560、4 项为 700、2 项为 1,000。第 71 项为五项每日任务里程碑 110000，奖励 25 水晶。固定奖励以 `rewards` 一次结算。
- 本地有可识别的同组已存任务时沿用其任务编号，其余账号默认使用 12.4.1 实录的新号五项。当前游戏日的完成与已领状态由实际游戏操作建立，原始存档片段保留。复查找到 8 份 12.4.1 和 82 份旧版含每日进度的应用层回包，涵盖新号组 1001 和多种满级组 1009 任务组合。原版 1004–1008 组的选取规则和每日轮换仍未知。脱敏复查记录在 `.local/phase41-43/shield-daily-implementation.md`。
- 同版 `GetAchievementReward` 成功样本确认次元贡献任务 1019190 返回完成编号、20 体力、神盾局绝对等级和经验。`GetAchievementDailyRewardAll` 和类别 1 的 `GetAchievementCategoryRewardAll` 根据原版读取代码接入，回复使用逗号分隔的完成编号。任务按实际好友送点、体力或金币支出、强化、关卡或指定对战结算进度。奖励和回执同事务保存，跨日迟到请求回显当前状态。原版批领界面及里程碑显示仍待实机验收。`MARVEL_QUIZ` 有 190 条 `shieldExp=100` 的当版定义，实际活动入口与领取待核。
- 按用户批准的本地规则，成功手打和扫荡每实际扣 1 体力给 10 神盾局经验，已接剧情、现有共用关卡、隐藏剧情及巨型首领胜利。原版 `GAME_CONFIG.BURNING_STAGE_TYPE` 启用 17 个阶段类型，`BURNING_POINT.bonusShieldExp` 给出额外经验参数，`ADD_SHIELD_EXP` 活动和能力 10013 另有加成文案。同版官服基础战斗经验、助燃与活动加成的叠加和取整顺序仍待证据。

## 验证与下一步

- 隔离 Git 树和集成工作树专项均为 5/5。覆盖两类改名券、商品 30500 的原价水晶购买、UTF-8 名称、旧字段保留、再次更名、重放、重登与重启、账号隔离、故障回滚和 `SaveOption` 持久化。神盾局核心覆盖门槛、跨级、体力上限变化与回满、上限和超额体力。类型 999 以人工邮件奖励经过既有领取事务验证落库与回执，集成测试还验证 `GetShieldLevelUpInfo` 的商品目录回包。自然游玩待验。
- 本轮隔离 HTTP 覆盖带历史片段的成熟任务组 1009、真实次元贡献领奖、神盾局经验与体力入账、同请求回放和跨日重启。另一用例从备选新号任务组实际支付次元换人费，确认每日金币进度在史诗任务提前结算后仍可用。联合团队战、战斗经验和装备成长等专项 27/27，详见 `.local/phase44-45/test-results/daily-team-shared-regressions.trx`。任务组及贡献起点为隔离夹具。
- 集中实机验收检查设置页改名、重登及社交投影。神盾局成长以未满级账号完成每日任务、单领与批领、成功手打与扫荡、升级和体力恢复，分别记录原版操作结果。
