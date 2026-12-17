# M3 第一章与基础技能成长集中验收

更新于 2026-12-16。此前1-1、队伍保存、首通奖励唯一性及重登/服务重启后的解锁保留已通过用户实机验收，剧情基础已同步 GitHub `0764e67`。本阶段扩展普通第一章1-2、1-3并接入基础技能成长；实现、自动验证及阶段实机验收均已完成。用户反馈“测试完毕，没有发现明显问题，可以继续了”。

## 本阶段交付

- 普通剧情第一章支持490101、490102、490103，沿用已验证的队伍保存、开局、结算、通关记录与持久化路径。1-3后显示2-1进度；第二章暂未实现，本次完成第一章后返回大厅即可。
- 当前资源表的1-2首次奖励为1020001/1020002/1020003各70及金币65000；1-3为10199001/10199002各400及金币85000。每次开局体力消耗4，普通掉落按当前表继续发放，首次奖励只发一次。
- `EnhanceSkill` 复用旧 `hero_skill_transaction.py` 和 `_enhance_skill` 的技能替换、扣费及英雄+转移回执语义。当前HERO_LIST引用的12.4.1技能相邻转移从同一版本HERO_SKILL提取；材料边、消费回包和跨级累计按完整账号事务处理。真实客户端集中验收仍单独记录。
- 钢铁侠第一主动技能100013501→100013502需要50000金币，2→3需要130000。正常成长流程使用1-2/1-3首通金币，不改现有初始余额和存档。
- 技能、余额和回执同事务保存，与重置共用协调锁。重复请求不再扣金币；迟到的旧回执不回写覆盖较新的技能或金币。角色等级、装备、其他技能及物品保持本次操作之外的实际存档状态。

没有照搬旧实现的额外请求长度、余额拒绝提示、多材料堆叠拒绝及各种 `invalid` 分支。成长等级条件来自当前12.4.1技能路线；不满足时保持现有无响应行为，不新增错误码或弹窗。

## 实现与验证证据

先检查旧项目实现、提取器、测试和真实抓包，再迁移并核对当前版本。旧技能提取器已迁入 `tools/extract_skill_catalog.py`，移除旧目录依赖，保留原分组、相邻等级和费用锚点逻辑。它从当前text读出168531行、130498条完整技能转移，再选取本阶段150条。独立重建的完整目录与旧提取器当前输出相同；从当前bundle直接重建的技能内容、三关剧情内容和公开协议字段样例逐字节相同。

34项.NET测试通过，涵盖第一章首次奖励与金币自然衔接技能升级、技能1→2和2→3费用、并发及迟到重复请求、失败回滚、账号隔离、重置、加密multipart HTTP以及服务宿主重建后的登录投影。Python内容与离线测试12项、采集工具5项通过；Release全解决方案构建0警告、0错误。证据及未完成语义见E23和协议规格。

自动化使用独立临时库与 `.local/m3-deck-validation` 输出，未停止用户运行的服务，未修改正式库、M2库或M3现有账号内容。启动脚本沿用已修复的UTF-8 BOM版本，没有修改；Windows PowerShell5.1及7的原离线兼容验证仍保留。新阶段实际运行与以下验收结果另记。

## 一次完成的实机验收

如果旧服务仍运行，先在原窗口Ctrl+C退出，再从项目根运行原命令；它会构建新版并沿用原M3验收存档，不自动清空账号：

```powershell
./tools/Start-StoryAcceptance.ps1
```

看到 `Now listening` 后打开原MuMu实例游戏，连续完成以下一组检查再回复：

1. 进入已解锁的1-2并通关，再通关1-3，检查结算、背包和关卡记录。首次金币分别增加65000、85000；每次开局体力扣4。完成1-3后返回大厅，不进入2-1。
2. 打开钢铁侠详情，进入技能，分别将第一和第二个普通主动技能从1级升至2级，每次金币减少50000，技能等级更新。使用单次升一级操作，本阶段不验“全部强化”或高级材料技能。
3. 若此前金币为25000且期间没有其他金币操作，打完两关应为175000，升两个技能后为75000。物品应保留相应首通奖励，首通不重复发放。
4. 重启游戏并检查第一章通关、技能2级、金币与物品；再退出并重启服务、重开游戏复核一次。最后告知整体是否通过，异常时给出发生在关卡进入、结算、技能升级或重登的哪一步及画面文字。

若中断后出现未恢复的连接记录，运行 `./tools/Start-StoryAcceptance.ps1 -Action Restore` 后再启动。无需清库、重采账号或重做此前1-1验收。脚本日志仍在 `runtime/m3-20261216-story/server.log`。

## 内容重建

运行服务只需要仓库内已经提取的内容文件。重新提取时先使用项目缓存，再使用 `.local/content-venv` 和 `tools/content-requirements.txt`；原始bundle、样本及完整目录保持私有：

```powershell
. ./tools/Use-ProjectCache.ps1
python -m venv .local/content-venv
./.local/content-venv/Scripts/python.exe -m pip install -r tools/content-requirements.txt
./.local/content-venv/Scripts/python.exe tools/extract_skill_catalog.py gamefiles/12.4.1/patches/20261216/text research/private/12.4.1/growth/skill-catalog-current.json
python tools/extract_skill_content.py --catalog research/private/12.4.1/growth/skill-catalog-current.json --capture F:/Codex/openmff/work/decoded_private/hero_skill_upgrade/mff_hero_skill_upgrade_002.json --starter content/12.4.1/starter-template.json --common content/12.4.1/team-response.json --output content/12.4.1/skill-content.json --fixture tests/MFFemulator.Tests/Fixtures/enhance-skill-shape.json
python tools/extract_story_content.py --bundle gamefiles/12.4.1/patches/20261216/text --shape F:/Codex/openmff/work/decoded_private/local_guest_story_state.json --tables-dir research/private/12.4.1/m3 --finish-capture F:/Codex/openmff/work/decoded_private/story_1_1_repeat/mff_story_1_1_repeat_004.json --stages 490101,490102,490103 --output content/12.4.1/story-content.json
```

英雄战斗经验增长、自然体力恢复、任务/成就推进、高级材料技能、其他角色技能组、第二章及以后剧情仍有未迁移语义。继续优先复用旧项目，只补已确认的缺口。

## 本阶段验收结果

用户已完成上述阶段测试，明确反馈没有发现明显问题。第一章三关与基础普通技能成长、重新登录/服务重启后的状态保持，按本阶段范围验收通过。未涵盖的材料技能、后续章节和周期玩法继续按缺口记录，不宣称全功能完成。后续开发安排见[审查跟进](review-followup-2026-12-16.md)。


## 2026-12-17 后续扩展（不改写上文历史验收）

材料技能现已接入，35,796条当前HERO_LIST引用相邻边，其中15,256条材料边；Hulk6→10为材料1330001×250、金币2272000。材料/金币/技能/回执同事务，跨堆、跨级、写失败、宿主重启、加密HTTP重放已验证。此扩展的原客户端实机尚待验，不继承上文普通技能的已验收状态。requiredHeroLevel保留为来源数据，本批没有新增服务器等级/余额门槛。原文“材料型未迁移”是历史缺口，最新状态见[Phase23/24](phase24-growth-fixes-2026-12-17.md)。
