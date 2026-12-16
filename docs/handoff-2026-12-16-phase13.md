# 新窗口交接：Phase13

更新于2026-12-16。本文件为当前交接入口；较早的session文档保留历史，不作为最新待办。

## 恢复顺序

1. 在 `F:/Codex/MFFemulator` 阅读AGENTS.md及已安装planning-with-files技能，运行其resolve-plan-dir.ps1恢复现有计划，不新建或覆盖旧计划。
2. 读取 `.planning/2026-12-12-mff-rebuild-preparation/` 的task_plan.md、findings.md、progress.md；计划文件被Git忽略，只在本机保留。
3. 核对git status与最新提交，再读docs/state-ownership.md、story-storage-migration.md、review-followup-2026-12-16.md及research/evidence-inventory.md的E23–E25。
4. 从Phase13开始推进，不重复开发已完成存储或要求用户重做整段已通过验收。

## 已完成与基线

- 目标为《漫威未来之战》12.4.1原客户端可玩的本机私服，.NET10/ASP.NET Core/EF Core/SQLite。
- M2多账号A/B/A、队伍/背包、重登与服务重启已实机通过。
- M3最小切片普通第一章490101/490102/490103、首奖唯一、通关记录、队伍保存及普通无材料技能成长已实机通过。不是全游戏完成。
- Phase12完成：StoryRuns/StoryStarts独立保存全部剧情历史，按账号/代次/场次或开始签名读取，奖励与回执同事务提交，不自动裁剪；队伍/技能回执未迁移。
- 旧数据启动时先增量建表，再在线备份并原子转换；保留未知字段/null、旧回执及资源，补缺失通关记录不发奖，Down可回填旧JSON。服务和AccountImport均已接入。
- 本机.NET50项通过、Release0warning/0error、模型一致；代码8bfceaf2a285160864e45b4a07b37c7cab226c83的GitHub Actions49729293249在Windows/Ubuntu均success，含Python、迁移和PowerShell检查。最终结果文档基线9bb1be208742071f3b355adf34ecc09497aa7182已推送且远端匹配；本次交接文档在其后提交，启动时核对最新HEAD。

## 数据与运行边界

- 原验收库 `runtime/m3-20261216-story/mff.db` 在本窗口结束前只读核对仍为旧结构及10场旧JSON记录，未执行Phase12升级。下次启动新版会自动备份转换，不要清库或重置。
- 真实在线备份副本 `research/private/12.4.1/story-storage/copy-1d592aa0/` 已验证10场/10条开始索引、资源/会话/其他进度不变，以及幂等、Down/Up、备份、完整性/外键。summary.json为摘要；测试结果在story-storage/test-results/story-storage.trx。
- 副本热点story60507→709字节，减少98.83%，历史载荷完整留在独立表；这不是总库空间或耗时基准。原始样本、账号库和临时工具不可提交。
- 本轮未操作ADB/客户端、未切换网络或启动用户服务；交接检查时5080未监听，后续需重新确认现场状态。
- 原启动入口 `./tools/Start-StoryAcceptance.ps1`；使用现有M3库。脚本运行期间添加本地server_info与ADB反向转发，退出清理恢复官方入口。不要直接打开游戏就假定已连本地，也不要为游客号创建副本。

## 外网与VPN结论

服务端没有运行时官服转发或下载；GetVersion读取本地模板，账号/玩法读取SQLite。本地配置websvr/websvr_ssl指向127.0.0.1:18080/NM/，ADB转发18080→5080；核心链路不需要VPN或互联网。E18的1029项清单已与设备资源匹配，不向官服实时请求更新信息。

但全客户端完全断网尚未实机验收：兼容响应含商城/论坛、playData CDN等外部链接，原客户端SDK或资源缺失/按需加载也可能触网。代码静态检查不能证明这些分支都不阻塞冷启动。不要自动抹除字段、禁用SDK或新增错误；需改行为仍遵守用户约定。

用户默认关闭VPN。只有明确需要官服采集或其他特殊网络路径时提前通知，不自动改代理/VPN。依赖下载、GitHub和当前对话服务联网与本地游戏运行需求分开说明。下一阶段集中验收可一并做关VPN启动；完全断网验证应在保留ADB/回环、客户端网络接口及已安装资源的情况下进行，不直接关模拟器网络接口。尚未通过时如实记录。

## 下一阶段

1. 优先定位 `F:/Codex/openmff/server/app/` 及work中的剧情、hero_skill_transaction、inventory_ledger、测试和真实解码样本，再核对当前12.4.1资产。已有逻辑/协议形状可用则复用，不从零重写；差异与缺口记证据。
2. 扩展后续剧情与材料成长，选择能实际衔接现有账号资源的完整可玩路径。出现真实第二背包调用方时才提取共用增减，不建万能框架。
3. 保留事务、历史回执、账号隔离、失败回滚和重启持久化；阶段相关实现/自动测试连续完成后一次实机验收，用户操作明显更快时交给用户。
4. 在该阶段实机核对新存储重登/服务重启、关闭VPN/必要离线场景及排名hgi回显后的日志。评分scr/rank仍为兼容基线，请求循环是否减少未证实，不添加限流/拒绝作为修复。

新增玩法限制、invalid拒绝、弹窗/报错须按AGENTS说明来源及影响并取得用户明确同意。低风险常规开发主动推进，高风险操作先说明影响及恢复方式。缓存统一 `. ./tools/Use-ProjectCache.ps1` 后放.local；中文PowerShell须UTF-8 BOM并兼容5.1/7。
