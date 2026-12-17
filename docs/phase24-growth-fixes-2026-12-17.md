# Phase23/24 接续与养成修复 — 2026-12-17

## 当前状态

**Phase23 与 Phase24 的本批核心问题已完成实机验收。** 早期文档中的“高级技能未实现”“资源尚未定位”和较小测试计数是历史时点；未实现的其他运营/玩法仍不因本批验收而自动完成。

| 工作 | 已实现/验证 | 剩余 |
|---|---|---|
| 启动与接入 | 显式 ContentRoot；生产 DLL 异目录启动 CSS/health/GetVersion；双 PowerShell 回归；设备配置、reverse 与 cdn.txt 核验；用户确认完整重启后正常接入 | 其他未实现运营操作仍按各自阶段记录 |
| 材料高级技能 | 当前版本 35,796 边，15,256 材料边；材料/金币/技能/回执同事务；跨级、多堆、回滚、重开与加密 HTTP 重放；用户确认客户端实测通过 | 真实回包仍仅在已测范围内成立，不扩展到未实现操作 |
| 宇宙种子 | 已定位 RenewData 将材料页签标志复位，响应保留 Login 的版本值；用户确认等待刷新后材料页签和升级入口恢复 | 不把该结论扩展为所有潜力前置自然解锁 |
| 升阶动画 | 当前表全部 132 个 anim_* 包已校验；精确资源路由；三个真实包经 PC/MuMu HTTP 逐字节验证；用户确认当前英雄/制服演出、回调与返回正常 | 不是完整 BundleEach 镜像，也不代表其他未准备资源均已覆盖 |

## 1. Phase23 启动器与连接

`Manage-DevelopmentScenario.ps1 -Action Run` 向生产 DLL 显式传 `--contentRoot`，从项目根启动也能读取 wwwroot。默认在 `research/private/12.4.1/bundle-each/manifest.json` 存在时传入资源目录和清单；可用 `-BundleEachDirectory` 改位置。

`Set-DevelopmentConnection.ps1` 支持 `Status / Connect / Restore`。仅操作带 development marker 的隔离目录，记录自己创建的 server_info、reverse 和可选 CDN 配置。`-LocalCdn` 使用客户端已有的外部 `cdn.txt` 机制，而不是修改 APK、hosts 或系统代理。Restore 先核对全部所有权与现值，避免发现冲突前部分删除。默认 Connect 不启用 CDN；本次设备已显式启用。

用户启动 MuMu 后的 `EXC_00000011` 现场：PC 5080 无监听、reverse 为空，server_info 仍正确指向本机。已恢复 reverse。外网可访问不能证明本地服务已启动。准备交接时未启动用户的 5080 服务；不应把临时测试子进程当作用户服务。

## 2. 当前版本材料技能

`extract_skill_content.py` 使用同一 12.4.1 bundle 的 HERO_LIST 技能引用，选择 HERO_SKILL 可唯一解析的转移；不沿用旧英雄白名单或旧费用。当前内容 35,796 条相邻边，其中 15,256 条材料边。歧义目录组仍排除并标注；不是全游戏所有技能保证可用。

权威 text SHA256：`623ff9bfa989b678086c1865f1ecafa50a8cf32b7991ca282919ee1e5dbad0a7`。

浩克第一技能：

| 转移 | 1330001 材料 | 金币 | 表中英雄等级 |
|---|---:|---:|---:|
| 6→7 | 40 | 448000 | 72 |
| 7→8 | 50 | 528000 | 74 |
| 8→9 | 70 | 608000 | 76 |
| 9→10 | 90 | 688000 | 78 |
| 6→10 合计 | 250 | 2272000 | 78 |

SkillService 累计相邻边消耗、按 ISN 跨堆消费，材料/金币/技能及历史回执在同一账号事务提交。`item:[{isn,qty}]` 返回剩余数，沿用旧英雄+转移回执身份，不因 cKey 更新重扣。没有新增金币不足或英雄等级不足错误码。表中 requiredHeroLevel 是来源数据，并非本批新增服务器拒绝条件。协议形状及回执语义机制来自 12.2 旧实现，数据来自 12.4.1；两者不可混称。

## 3. 宇宙种子根因及证据边界

活动存档第三账号的浩克 `1000246`、lv80、pg14、mLv82、GrowType1，持有 9982/type353 数量 1,000,000。当前 ITEM 把 9982 定义为 ConsumableExpMaterial3rd；Login/SyncData 没过滤该库存，不能修改物品类型或伪造更多材料来掩盖问题。

12.4.1 原生代码：
- `MyData.ParseInfo` 在 `0x19f0140` 将 `levelupPopupTabOpenYn` 写入 `+0x5a8`。
- `MyData.OnRenewDataOk` 在 `0x19fd498` 调用 RenewData.LoadJson。
- `RenewData.LoadJson` 在 `0x1f658b8` 以默认 0 读取该字段，`0x1f658d0` 无条件覆写。
- 服务用缺字段的 SyncData 模板回答 RenewData，导致登录时开启的材料页签被周期刷新关闭。

AccountResponses 现在为 RenewData 补同一 Login 模板中的值，不硬编码新解锁、不改玩家进度。`GetExpPotionCount(type=3,...)` 依赖此标志；经验芯片、英雄碎片走其他分支，所以它们可选不推翻这个原因。隔离测试已覆盖 Login→三次 RenewData→种子升级至82及重复不重扣；用户已在完整重开并等待刷新后确认材料页签与入口恢复。

## 4. 动画资源与模型/制服播放

升阶不是独立视频。旧项目 `work/animation_cdn_audit_20260907.md` 和本轮当前版本检查一致：由当前模型的 HeroPreviewDesc.AnimationList 选择动画资源及连续片段。

当前原生入口：`LobbyCharacterView.GetCotinualAniPath 0x12b8bec`，`SceneHeroResult.PlayTier3Ani 0x236afd4`，`PreDownloadTier3Ani 0x236b094`，播放协程 `MoveNext 0x236b65c`。按 `{0}{1:D2}` 查至多十个编号，走 `tier3_cam` 或 `skillup_cam`，请求完成后 PlayCountinualAnimation，并检查 idle/wait 与镜头恢复。不能用旧版 RVA 代替当前证据，也不在服务端硬编码制服动画选择。

12.4.1 text 的 TextAsset `BUNDLE_EACH` 是 Base64 编码 UTF-16LE TSV，3,809 条 NAME/HASH/SIZE/ZIP_SIZE/SIMPLE_HASH。现有235个语义包与表中 MD5 匹配。原先两个10字节缓存之一 `2946267AE33AF127955A719AF85CAE79` 实际是 `shop_mission_shield_level1`，**并不是升阶动画的直接证据**。

第一次使用编译内置 CDN token 请求动画404；随后读取官方 server_info，发现真实 `download_cdn_token` 优先级更高，正确目录下载成功。官方配置的 download_version=12.4.0 不代表借用旧动画：所有包都依据本地12.4.1当前索引逐个校验。资源仅保存在忽略的私有目录。

`prepare_bundle_each.py` 校验 source bundle SHA256、ZIP长度、唯一成员名、原始大小、原始MD5与CRC，生成精确 manifest；坏404体不发布，先前已验证批次保留。全部132个 anim_*（约65MB）已取得且校验通过。没有下载其余所有 BundleEach 内容，不是完整离线 CDN 镜像。

路由只服务清单中存在的文件：`/BundleEach/{HASH}.zip` 与 `/mheroesgb/DIST/Android/{32位小写目录}/BundleEach/{32位大写HASH}.zip`。未知资源404/no-store；已知ZIP immutable。三个真实包（Hulk/CaptainAmerica/IronMan）在 PC 与 MuMu 临时HTTP请求得到相同字节。Hulk ZIP SHA256 `bf888a0e45064babb0034968c582b24ce3e37180760d9ce4515aa941f717128b`，其内8个 AnimationClip；另两个16/24个。用户已在当前英雄/制服路径确认实际播放、完成回调和返回流程正常。

## 5. 实际设备与存档

- 活动库 `runtime/development/my-growth-test` 未重建、恢复或修改游戏进度。连接所有权 JSON 在此目录，属于工具元数据，不是账号变更。
- MuMu 当前 server_info 为之前本地配置；reverse 为18080→5080；新增 cdn.txt 内容为 `http://127.0.0.1:18080/mheroesgb/`，会影响客户端资源基础地址，完整退出重开后读取。
- 曾执行 adb root 以读应用内部目录，只重启调试daemon；随后已恢复/核验 reverse。hosts/NAT未更改。没有切到官服登录或改变VPN/系统代理；远端Git使用已有系统代理作单命令参数。
- 两个原有10字节坏缓存保留。此前用户要求不清客户端缓存；需要清理某个明确文件时另说明，不把“本轮没必要做”表达为普遍禁止。
- 当前主资源已在设备；CDN覆盖只提供动画，尚未验证启动期是否有其他缺资源请求或server_info路径依赖。不要宣称全断网完成。

## 6. 验证与待办

本批最后源码状态：143项.NET全量通过，33项Python通过，5项采集测试通过；PS7与PS5.1：启动场景各8、连接（含CDN）各12、旧启动器各5；EF模型无待生成变更。新增加密HTTP材料技能跨6→10、宿主重启、Login/SyncData剩余数与幂等重放已覆盖。历史数字不验证后续新改动。

公开文件独立导出构建/测试及GitHub同步结果由本页末尾的最终补录记载；本批原客户端集中验收已由用户确认完成，Phase23/24的核心范围可收口。GitHub Actions `50041491788` 已完成且 `success`，其 `head_sha` 为 `09e775acae0843e37cb6aa76ce3fdadcee0b0ffe`。

下一会话：
1. 读取本地最新 handoff 和计划；核对 git/远端同步结果。
2. 核验公开构建产物及资源清单；启动既有隔离库，不运行Create/Restore。
3. 原客户端集中验高级技能、种子页签（等待周期RenewData后再次打开）、对应英雄/制服升阶演出；采集服务器路径日志与必要的客户端证据。
4. 若演出仍卡，沿上述模型/AnimationList→下载→播放/idle回调追查，不用假200、替代视频或旧包蒙混。

```powershell
cd F:\Codex\MFFemulator
./tools/Set-DevelopmentConnection.ps1 -Action Status -DataDirectory F:/Codex/MFFemulator/runtime/development/my-growth-test
# 若模拟器重启使转发丢失：
./tools/Set-DevelopmentConnection.ps1 -Action Connect -LocalCdn -DataDirectory F:/Codex/MFFemulator/runtime/development/my-growth-test
# 启动原有测试存档，不是创建或回档：
./tools/Manage-DevelopmentScenario.ps1 -Action Run -DataDirectory F:/Codex/MFFemulator/runtime/development/my-growth-test -SkipBuild
```

若修改了源码，先构建；没有相应Release产物时不要用SkipBuild。不要为了重复升阶演出回档用户活动库，可另外创建明确命名的临时测试目录或与用户商定测试对象。


## 最终公开文件验证（2026-12-17）

独立导出202份公开文件至 `.local/public-phase24`，不含原始游戏资源、私有日志、运行数据库或本地计划。独立还原/Release构建成功，0警告/0错误，143项.NET、33项Python、5项capture通过，双PS宿主的8项启动和12项连接检查通过；EF模型一致。源码与独立导出一致。运行 `50041491788` 已由 GitHub Actions 报告 `success`，远端 `main` 的 `09e775a` 已核对；其后的文档补录运行 `50046600132` 在两个 runner 的统一回归 step 失败，GitHub API未提供匿名详细日志，本地按同一命令集重跑已通过，待下一次公开运行复核。

## 实机验收收口（2026-12-17）

用户确认：“上一轮几个问题全部得到解决”。本次现场以 `Run -SkipBuild` 启动既有 `runtime/development/my-growth-test`，完整停止并重开 `com.netmarble.mherosgb`；服务端收到 `GetVersion`、`Login`、`Login2`、多次 `RenewData`、`PHUseHeroMap` 与 `EnhanceSkill`。设备证据保存在忽略目录 `.local/phase24-live-20261217-194129/`，包括 `device-logcat.txt` 与 `mff.db.copy`；未调用 `Create`/`Restore`。

用户确认覆盖材料型高级技能、`RenewData` 后宇宙种子材料页签及升级入口、当前英雄/制服升阶动画资源加载/演出/完成回调/返回流程。该结论是真实客户端验收，不扩展为全客户端完全断网、未实现运营操作或完整 BundleEach 镜像已完成。
