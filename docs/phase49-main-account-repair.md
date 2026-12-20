# E17 大号验收档修复

用户报告返回大厅反复出现「向导任务」和「需要帮助吗」，以及进入本地服后主题任务全空。通过 5048 本机测试服务核对到当前选中的确是 2026-12-16 的 E17 大号，入口使用 `runtime/development/phase48-giant-solo`。用户核准继续使用此快照，暂缓重采。

- E17 的 Login 与 Login2 均有 12 条主题任务章节，其中 10 条使用当版完成标记。Login 还包含 87 条收藏物件、6 个收藏领奖编号、12 组豪华领奖状态和 18 个头像编号。旧模板转换遗漏了这些字段，导致服务使用空主题进度。修补导入字段，并让 Login、Login2 和含主题任务字段的后续回复使用同一个账号进度。
- 本机日志确认两个原版回调 `PopUpGrowthMission`、`GetGuideTipPopUp` 未处理。12.4.1 的大厅分别读取 `growthMissionInfo.popUpCount` 与 `guideTipPopUpList`。E17 已记录正数展示次数和三个已提示编号。服务现在确认展示、按账号保存并在重登回传，重复请求不会重复加计数或添加编号。导入也保留已有帮助页领奖记录，按同一源确保不会被空兼容字段替代。
- 「隐藏按钮」操作改变帮助按钮的客户端选项。返回大厅自动弹窗由上述进度控制。两者通过各自的原版行为生效。

回填从同一份 12.4.1 E17 玩法快照提取。对 5048 在用库做 SQLite 在线备份，在副本核对账号模板、代次、英雄和背包实例，然后补写八个缺失字段。补写不重开账号或发放已有奖，数据库已存在的不同值会停止本次回填供复核。

当前验收服务为 `127.0.0.1:5080`，使用 `runtime/development/phase49-e17-acceptance/mff.db`。MuMu 的 `tcp:18080` 转发至电脑的 `tcp:5080`。原 5048 测试库位于 `runtime/development/phase48-giant-solo`，仍可用于对照。

- 修复前一致备份 `runtime/development/phase49-e17-acceptance/backups/phase49-before-guide-epic-20261220231751.db`，SHA-256 `9b43a813cbdfe23ad6f39bcaad34e13afa65a1aa63e0ee47ea172e5692f9b06c`。
- 修复后恢复点 `runtime/development/phase49-e17-acceptance/backups/phase49-e17-acceptance-20261220231751.db`，SHA-256 `0a25f61a13edb1c0183cc86fe49824c47cc565b6b74d684aa4aae94fcbb9b1cb`。要回到本次交付状态时可用此恢复点启动新的隔离库。
- Release 构建 0 警告、0 错误。账号及关卡回归 146/146，导入 Python 测试 4/4。真实 E17 隔离副本两次启动及重启、SQLite 完整性和外键、主题进度与弹窗字段均已核对。引导手动领奖请求仍待独立接入，本次保留原来的领奖状态。

原版实机验收待确认。完全退出游戏再登录，从队伍或其他界面返回大厅两次，检查两种弹窗是否再次出现。进入主题任务核对已完成和进行中的章节。

## 后台管理页面

独立 Release 构建曾漏带 `wwwroot/site.css`。管理页 HTML 返回成功，样式返回 404。项目文件已明确把 `wwwroot` 复制到构建输出，现用部署补齐文件后重启。实际 5080 的账号、物品与资源、商城三页均引用同一带版本的样式，服务返回 200 和 `text/css`，文件与源码一致。2026-12-20 用户确认后台页面恢复。

接续时从 Release 输出目录启动服务，令工作目录指向含 `wwwroot/site.css` 和 `content/12.4.1` 的目录。显式设置 `MFF:DataDirectory` 为上述 E17 验收库的目录，沿用当版 BundleEach 目录与清单。通过 `/health`、启动日志的数据目录和后台页面的样式请求核对启动结果。当前启动日志为 `.local/phase49-main-account/restart-20261220-232913.out.log`。
