# Phase18：英雄养成前置与装备/类型养成

2026-12-16。用户已明确优先养成；时间/资源周期、广泛任务领奖、剧情材料扩展和GM即时刷新后排。此文为本批交接，区分实现、自动验证、实机状态。

## 解锁前置不是完整任务领奖系统

用户两张截图已保存在私有`research/private/12.4.1/phase18/`。目标12.4.1代码与GAME_CONFIG现已核对：

| 功能 | 当前常量 | 原版关卡前置 | 其他条件 |
|---|---|---|---|
| 英雄类型 | UNLOCK_TYPEKIT_STAGE=540301 | 派遣3-1 | 当前英雄达到60级且已开发潜力（pg>=1） |
| 宇宙能源（ISO-8） | UNLOCK_ISO8_STAGE=540103 | 派遣1-3 | 后续槽位/套装条件按该领域再核对 |
| 乌鲁 | UNLOCK_URU_STAGE=540104 | 派遣1-4 | 所属英雄装备的槽位条件 |
| 特殊装备 | UNLOCK_SPECIAL_GEAR_STAGE=540205 | 派遣2-5 | 实例及槽位条件按该领域再核对 |
| 神器 | UNLOCK_PRIVATE_STAGE=540402 | 派遣4-2 | 后续神器领域条件另核对 |

表内540xxx来自当前GAME_CONFIG，并与当前STAGE的chapter/step交叉核对；不是根据界面文字猜的ID。所有前置均保留，未添加默认通关或修改客户端。

代码链：`SceneHeroInfo_Intergration.SetTabLockState`（0x235ecfc）读取GlobalConstants偏移0x2ec/0x2dc/0x2e4/0x2e8，调用`UnLock.IsStageClear`（0x1d82e70）→`StagePlayInfo.IsStageClear`（0x1fb68f4）。因此标签锁读取账号的`stagePlayInfo.stageClearInfo`，不是签到、任务或成就的领取标记。英雄类型面板`HeroInfoSynastryIntension.SetMaterialAndLock`（0x125bbd0）另外检查HavePotential、IsPotentialOpen及级别；`IsPotentialOpen`（0x1ed86c0）读取英雄潜力字段>0。最初查到的FarmingStageSystem最高难度是另一条调用路径，不能替代此处派遣关卡通关记录。

只读有界反汇编和提取原始GAME_CONFIG在`.local/hero-development-20261216/`，公开数值在`content/12.4.1/hero-type-content.json`的unlockConditions。未伪造函数/地址，REA当前没有打开的二进制目标且配置原生提供者不能直接处理该ELF，实际分析用项目既有离线pyelftools/Capstone读取目标文件。

## 已实现的两个关联模块

### 普通四件英雄装备

- `EnchantEquipment`：当前材料/金币、单次确定性或概率累积EP、升阶、自动继承原属性类型并追加该档属性。
- `AutoEnchantEquipment`：自动选择现有材料；确定性阶段按可承担的等级连续到相应边界，随机阶段到一个相邻等级为止，返回实际tryCount。随机连升资源不足以完成时事务不提交中途消耗。
- `ChangeEquipmentOption`：单次与自动批量属性变更，沿用旧完整属性列表更新语义；保留每档属性值、更换属性类型。自动批次数从当前GAME_CONFIG的EquipOptionConsecutiveChangeCount读取（当前10），目标类型命中即停止。
- 保留同英雄其他装备、乌鲁、未知字段。不会为完成测试把英雄改成其他阶级，模型支持有相应状态的英雄使用当前表内路径。
- `useCash=0`普通材料路线已实现；现金快速强化本批未接线，不能把这部分称为全部装备操作已完成。

### 英雄类型强化

- `EnchantHeroAttribute`：接入1–6阶段、当前概率/金币/材料；失败消耗对应资源但不提升等级，重复请求不会重抽或重复扣费。
- `UseItem itemType=321`：当前类型强化券目标等级和扣除，保留其他英雄/账号状态。
- 请求isn编码分别采用普通强化Base64序列号、券使用十进制序列号，已经与当前客户端PacketTransfer.IntensionSynastry发送和回调字段核对。
- 保留原版60级/开发潜力前置及客户端派遣标签锁；不通过任务领奖或假通关绕开。

两模块写入统一经过IHeroGrowthAccountStore/AccountAdministration的账号锁和SQLite事务；新增回执存现有HeroGrowthReceipts并与状态同事务提交。没有新增表，现存档不需要额外schema迁移。已扩充既有迁移的旧JSON回收类型列表，使Down→Up时新回执同样能恢复；未改变旧回执内容、未清历史。

## 数据来源与复用

机制优先复用旧`hero_equipment_transaction.py`、`hero_equipment_auto_transaction.py`、`account_store._change_equipment_option`、`material_type_transaction.py`及对应测试/协议字段。旧invalid、固定目录数量、固定最大尝试数等不照搬；现有通用接口未新增错误码。

当前本地text SHA-256：`623ff9bfa989b678086c1865f1ecafa50a8cf32b7991ca282919ee1e5dbad0a7`。

- 装备：33,336行、32,160转移、294个英雄组、60条EP分布、192个属性组。旧装备目录32,700行不是当前上限。
- 英雄类型：7,629个英雄形态、144条强化规则、5种券。当前新增形态由当前表决定，不沿用旧白名单。
- 原始GAME_CONFIG里的MaxEnchantEquipmentRank=20不作为所有英雄路径上限；当前装备表有真实至30级路径，使用有证的实际路径，不据单一全局字段误加限制。
- 公开摘要：`research/equipment-content-12.4.1.json`。两个运行文件均从目标bundle独立重建逐字节相同。

重新提取命令（不修改账号存档；已有内容先备份）：

```powershell
. ./tools/Use-ProjectCache.ps1
./.local/content-venv/Scripts/python.exe tools/extract_equipment_content.py --bundle gamefiles/12.4.1/patches/20261216/text --output content/12.4.1/equipment-content.json
./.local/content-venv/Scripts/python.exe tools/extract_hero_type_content.py --bundle gamefiles/12.4.1/patches/20261216/text --output content/12.4.1/hero-type-content.json
```

运行和公开测试不依赖UnityPy、本地游戏安装包、旧项目或个人账号资料。

## 验证状态

当前工作区99项.NET、22项Python通过。172份公开文件独立导出也完成全解决方案Release构建（0警告/错误）及99项.NET；不依赖旧项目、原始游戏文件或个人存档。测试覆盖单次/连续确定与概率档、全部6级类型强化、券、概率失败扣费、重复请求不重抽、其他账号隔离、历史多堆选料、事务写失败回滚、未知字段/乌鲁保留、重置备份、Down/Up及加密multipart HTTP和服务宿主重建后的Login投影。原先一次随机秒边界导致UpdatedAt差异的测试已改固定时钟，保留业务断言，不放宽生产行为。

TRX在`.local/hero-development-20261216/tests/combined.trx`，Python日志同级。追加测试后本批最终数字以此文更新及实际TRX为准。

这些是自动结果，不是原版客户端实机验收。用户在本轮离开期间，未停止/启动其服务、未操作模拟器/网络、未改原运行库或给账号补假通关。此前999堆叠实机已过，本批不要求再重复。

## 用户返回时集中核对

1. 无派遣锁的普通装备可直接使用原账号和原启动方式验证本批强化/自动/属性变化，最后统一核对重登/服务重启。
2. 英雄类型、ISO-8、神器等后续领域需要既有真实进度满足前置的账号，或实现产生真实通关记录的必要派遣流程。可以用已经采集并保留真实进度的大号做隔离验收，不需要恢复官服身份或复制模拟器实例。
3. 若用户希望同一初始号自然解锁，建议另做截至所需关卡的真实派遣前置流程（不是广泛剧情扩展）。是否将其提到下一批前面，等用户返回决定；绝不为消锁默认写入通关或发放成就。
4. 当前类型需要开发潜力；潜力开发与后续高阶成长尚未接线，是接下来的关联养成模块。需要该状态的实机不当作当前初始号已可访问。

待后续几轮的养成顺序：潜力/等级上限/阶级和高级技能 → ISO-8/乌鲁/特殊装备/神器及制服各自完整模块；每项先复用旧实现并核对12.4.1新增/变更，按实际依赖调整，不宣称本批已经完成所有养成。

## GitHub与恢复

提交仅包含公开代码、运行配置、脱敏证据摘要与文档。初次远端探测遇到Empty reply、schannel握手失败和openssl低速超时；本机VPN/代理未修改，远端结果尚不能宣称成功。先形成可恢复本地提交，能连接时再推送并核对真实SHA/CI。

本轮改动前备份和关键源资料保存在`.local/hero-development-20261216/`，包括`before-equipment.zip`和`docs-before-final.zip`。当前项目包含前几轮未提交成果，阶段提交会一并保留；不会reset或覆盖用户成果。


## 后续更新（Phase19，2026-12-16）
上文“潜力未接线/等待用户决定”是Phase18交付时点：现已接入三段潜力开发、强化、等级及普通T2/T3晋升，详见[Phase19](phase19-higher-growth.md)。探索点产出及T4最终晋升等边界仍单列，未伪造存档。用户已选定下一步优先实现至派遣4-2的真实流程，用自然通关解锁各养成标签。
