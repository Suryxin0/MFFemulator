# 当前版本账号采集

工具位于 `tools/capture/`，依赖保存在 `.local/capture-venv`，证书、密钥、PCAP、代理流和明文只保存在 `research/private/capture/`。当前会话恢复信息在 `runtime/capture-active.json`。不依赖旧项目或旧 Python 3.13 环境。

## 环境准备

在项目根目录的 PowerShell 运行一次：

```powershell
./tools/capture/Setup-Capture.ps1
```

该命令只准备主机环境，不修改设备。MuMu 自带 ADB 默认位于 `F:/Software/MuMuPlayer/nx_main/adb.exe`，其他位置使用 `-Adb` 指定。操作明确指定设备，避免多个实例时选错。

## 登录快照

先在 MuMu 中登录要采集的账号，确认能进入大厅。然后执行：

```powershell
. ./tools/Use-ProjectCache.ps1
./tools/capture/official-capture.ps1 -Action start -Label main_1241 -DeviceSerial 127.0.0.1:16384
```

start 请求 ADB root，在设备上启动 tcpdump，并为该游戏的 HTTPS 引导连接临时设置 CA 挂载、NAT 和 ADB reverse。它重新启动游戏，以取得本次 PreLogin 解码材料。不会清数据或切换账号。游戏自动进入大厅后，运行：

```powershell
./tools/capture/official-capture.ps1 -Action status
./tools/capture/official-capture.ps1 -Action ready
./tools/capture/official-capture.ps1 -Action stop
```

ready 验证本次密钥并移除临时代理路径，stop 停止抓包、拉取文件、离线解码并清理会话资源。只采登录快照时，进入大厅后即可 ready/stop，不需要领奖或消费资源。

若采集后续具体玩法，在 ready 后执行对应操作，等待最终结果再 stop。每次只做一个明确场景，记录进入页面、开始、完成和返回的动作。当前工具通过设备端明文 HTTP 抓取游戏包，HTTPS 引导由代理记录；如果某功能改用其他传输，需要另行适配，不能仅凭 HTTP 数量判断数据完整。

stop 输出会话名和 manifest。用实际会话名替换下面的 `SESSION`：

```powershell
./.local/capture-venv/Scripts/python.exe tools/capture/export_account_state.py `
  --decoded research/private/capture/sessions/SESSION/decoded `
  --output research/private/capture/sessions/SESSION/account-state.json `
  --version 12.4.1
```

用户已确定的教程后初始号额外传 `--tutorial-completed`。导出要求成功的 Login 与 Login2 同属一次会话，不把缺失响应或混合账号当成完整登录快照。输出保留原始响应和来源摘要；它不是全游戏所有模块或可恢复官方身份的导出。

## 失败与恢复

`-Action preflight` 只检查环境，不申请 root；普通 shell 权限不足时可直接使用 start，由它请求 root。已有会话时先 status，不要再 start。

操作失败后保留 `runtime/capture-active.json`，依据阶段重试 ready/stop。完全放弃会话使用 `-Action abort`，清理只限会话记录中的进程、路径和规则。解码失败时原 PCAP 和密钥仍保留；`-Action stop -SkipDecode` 可先完成归档，之后单独运行解码器。不要通过清游戏数据解决工具问题。

官方游客身份无需长期保留；用户已明确不需要为此创建或保留模拟器副本。E16 登录快照和私服初始模板是本项目需要保留的成果。

## 离线导入到独立验收库

先停止目标数据库对应的服务。初始号直接使用已生成的 `content/12.4.1/starter-template.json`；增长账号先从私有快照生成账号模板：

```powershell
python tools/extract_starter_template.py --source research/private/capture/sessions/SESSION/account-state.json --output research/private/capture/sessions/SESSION/account-template.json --allow-progressed
dotnet run --project tools/MFFemulator.AccountImport -c Release -- research/private/capture/sessions/SESSION/account-template.json runtime/m2-20261216 "M2 Main B"
```

导入只新增本地账号，复用账号创建事务，不覆盖已有账号。角色、余额、物品、卡组、教程和剧情进度来自样本，官方会话及账号昵称不复制。增长账号保留账号范围内的物品序号以维持穿戴引用，初始号生成本地序号。其余未归属模块仍采用现有兼容响应，不把导入称为全功能官方存档恢复。

开启服务后，可以把A/B样本交给 `tools/capture/verify_local_accounts.py` 做真实管理表单和加密HTTP对照；它会切换所选账号，结束后选回A，因此应在用户实机操作前执行。

## 验证

```powershell
. ./tools/Use-ProjectCache.ps1
./.local/capture-venv/Scripts/python.exe -m unittest discover -s tests/capture -p "test_*.py" -v
```

2026-12-16 已在原版 12.4.1 游客号完成实际采集：9 组请求/响应全部解码，Login/Login2 导出成功，6 名角色、2 条背包记录。代理、设备规则和文件清理均已验证。该账号的当前版角色、物品和 8 项进度已用于运行模板；其他运营模块仍有旧版兼容响应，不能据此声称已完成全部玩法。
