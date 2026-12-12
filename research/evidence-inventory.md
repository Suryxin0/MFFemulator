# 资料与验证索引

更新于 2026-12-12，目标客户端 12.4.1。以下本地路径用于追溯资料，服务运行使用项目内的内容文件。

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

当前模板包含六项资源、六个角色、三条背包记录和八个进度片段。Login/Login2 已从账号状态投影 `accountInfo`、`ugi`、英雄、背包、阵容、教程、剧情进度和卡组片段。其余模块暂用标明来源的 12.2.0 兼容响应，12.4.1 实机仍待验证。

- 源资料标识为教程已完成。六个角色均为 60 级，体力 `ge=340`、容量 `gmaxE=40`。这些值作为观测事实保留，12.4.1 初始奖励与角色状态仍待核对。
- `characters[].detailsJson.bcts=1788534000` 和 `stagePlayInfo.nwrt=1789088400` 是保留的捕获值。字段语义及初始化方式需进一步确认。数据库创建时间使用当前 UTC 时间，游戏领域的这些字段尚待专门处理。
- 已抽取教程记录为 `[1,161,166,167,183,168,169,170,171]`，`introTutorialSkip=2`，`afterTutorialBranch=1`。需以当前客户端确认后续解锁与奖励状态。
- 抽取工具显式选择玩法数据，并保存源版本、目标版本、源哈希和待验证标记。账号身份与内部会话由本地系统创建。
- 六个初始角色已达到 60 级，第一条可玩验收中的基础成长操作需要结合当前初始状态选定，例如资料支持的技能或装备成长。
- 已确认的个人资料及资源时间锚点在建号和重置时初始化。昵称暂用 Base64 编码的 `Agent{账号ID}`，与 PreLogin 一致。已确认的社交身份、论坛身份、公告和邮件提示清空，其他旧运营日历值仍待逐项核对。
- 早期账号缺少新增进度片段时，读取使用账号创建时间补默认片段。该兼容路径保留已保存的余额、角色、物品和进度。

## 已验证的工程范围

| 功能 | 实现情况 | 验证情况 |
| --- | --- | --- |
| 账号网页、建号、备注、选择 | 已实现 | 真实 HTTP 表单测试及浏览器建号检查通过 |
| SQLite 模式迁移与持久化 | 已实现 | 新库启动、迁移、重新打开及模型一致性检查通过 |
| 账号状态与游戏会话隔离 | 已实现 | 切换账号后旧会话绑定、选定账号和密钥恢复、目标重置失效测试通过 |
| 重置、备份、失败回滚 | 已实现 | 目标重建、其他账号数据核对、失败重试和副本恢复测试通过 |
| GetVersion、PreLogin、CheckAccount、IamAlive | 已实现 | 独立官方版本响应、加密 multipart HTTP 测试通过，客户端待验收 |
| Login/Login2 账号投影 | 已实现 | 余额修改、账号隔离、重启、重置、旧进度兼容测试通过，客户端待验收 |
| SyncData、AttendanceInfo、ChangeNMSCommonLog | 待实现 | 已有旧响应资料，当前客户端顺序待验证 |
| 普通剧情结算与基础成长 | 待实现 | 客户端验收待进行 |

当前 15 项测试均通过。NuGet 直接及传递依赖审计未报告已知漏洞。旧项目全套测试在当前 Python 3.14 环境存在原生依赖与资料缺失问题，先前结果为 848 项中 78 失败、134 错误、15 跳过，迁移时仍需逐项检查适用性。

## 接续顺序

1. 补齐启动链剩余操作，特别核对 AttendanceInfo/SyncData 中数据归属，避免旧响应覆盖数据库余额和背包。
2. 确认当前新号初始状态和时间字段，逐项替换旧运营日历兼容值。
3. 核实当前 server_info 寻址及本地接入路径，完成真实客户端 A/B 两账号主页、重登与服务重启核对。
4. 复用剧情与成长资料，完成首条可玩流程和事务测试。

MuMu 的官方 ADB 端口由 `mumu-cli info -v 0` 报告为 16384，最近检查连接正常。游戏在检查时未运行，shell 无应用私有目录读取权限，root 可用性未核实。本轮未更改路由、hosts、CA 或客户端配置，本地 smoke 服务已停止。2026-12-12 按用户要求暂停，实机游戏流程尚待进行。

## 12.4.1 封装与预登录核对

E09 为当前 ARM64 方法边界内的反汇编，保存在 `research/private/12.4.1/login-bounded-assembly.txt`。边界由 E06 相邻方法地址确定，ELF 重定位用于解析字符串引用。已核对 `MakeHeader` 的 FF 标志、三字节大端正文长度、随机字节和 ASCII 会话，空会话使用 22 个零。`GetRoutine` 优先使用会话包密钥，加密正文后调用 `MakeHeader`。`PacketDecode` 尝试首选密钥并回退另一密钥，随后调用原始 Snappy 解压。`UsePacketKeyFirst` 对 GetVersion/GetNotice 优先使用启动密钥。

`PreLoginOK` 在会话长度至少为 26 时取末尾 8 字符并从会话移除，再取 cID 末尾 8 字符拼接成包密钥。账号 ID 来自 `desc.uID`。这部分为静态分析确认，实机验收待进行。PostSSL 使用公共完成路径，`CryptUtil.Decompress` 在 Snappy 异常后直接用原始字节解 UTF-8，支持 AES 包装的纯 JSON。完整启动行为仍待实机确认。

E10 为当前 `classes2.dex` 中 `com.seed9.unityplugins.UnityPluginCommon.getAesKey` 的方法指令，已定位 const-string 与 return-object，确认启动材料与旧实现一致。检查产物保存在 `research/private/12.4.1/java-bootstrap-evidence.txt`，文档省略具体材料。

上一轮 Ghidra 无边界反汇编造成内存耗尽，Java 进程已退出。本轮改用 Capstone/pyelftools 对有限方法区间检查。旧 Ghidra 输出只包含不完整函数，结论采用本轮边界明确的结果。

## 当前版本公共响应与实现决定

E11 为正常无凭据请求 `POST https://gs-mherosgb-game.netmarble.com/NM/GetVersion`，正文为 `platform=0&ver=12.4.1`。HTTP 200 返回 128 字节，SHA-256 为 `b1c2ca41426bfe4fea011d92911fcfd78e0d69aaae809ceb4d11b498a8f8c720`。AES/原始 Snappy 解码后为 err=0、now=1797064734、desc.ver=null 和 nslc 数组。原始资料保存在忽略目录，公开 fixture 供独立解码测试。旧版包含 1,015 条资产记录的 GetVersion 未用于当前响应。

游戏 HTTP 入口暂定畸形请求返回 400、未知会话返回 401、未实现操作返回 501、未选账号 PreLogin 返回 503。这些属于本地实现选择，真实客户端错误处理尚待验证。游戏写入用例接入时需复用账号代次、事务和管理操作协调路径。
