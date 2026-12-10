# 更新记录

## 0.2.3

- 设置新增「关闭按钮」行为：最小化到托盘（可从托盘图标恢复/退出）或直接退出。
- 下载中心：nxm 链接改为进入队列，按顺序逐个下载；左栏下载时只显示一个旋转图标（多于 1 条带数量角标），点击打开下载中心，可查看队列状态并清除已结束任务。
- 新增 Steam 信息识别：注册游戏后可从 `steam_appid.txt` 或 Steam 库清单反查 AppID，抓商店头图缓存为左栏图标（数据源 `api.steamcmd.net`，与 SteamSideload 相同，不抓 steamdb 网页）。

## 0.2.2

- 修复 Nexus 下载文件名是 GUID（`5e293b74-…`）被当成"不支持的压缩格式"：现在先看 `Content-Disposition`，再按文件头魔数识别 zip/7z/rar，识别后改成带扩展名的名字再导入。
- 修复网页 `file_id` 与 v3 对不上：先按文件版本匹配；仍不中则查旧版 v1 `files.json` 把 file_id 换成文件名，再回 v3 按名字匹配；最后才退回主文件并提示。
- 修复下载进度回调在线程池执行导致 `CoreWebView2 can only be accessed from the UI thread`：宿主统一切回 UI 线程，Core 改为同步转发字节进度。
- 左栏去掉占位的「+」按钮；底部改为显示 Nexus 下载进度（文件名 + 百分比）与版本号。
- 修复 nxm:// 下载报 "Mod not found"：链接里的 mod id 是站点号（game_scoped_id），现在先用 `games/{domain}/mods/{id}` 换成全局 id，再列文件。
- 修复 nxm:// 的 file id 对不上：该编号可能是「文件版本」号，现在会到各文件版本里匹配；实在找不到则退回最新可用版本并在结果里提示。
- 设置页改版：支持的游戏改为可折叠；「更新」并入「关于」；新增 Nexus 账号（在界面里保存并校验 API key，不再需要命令行）。
- 点 nxm:// 但没保存 key 时，会自动跳到设置页并提示去填 key。
- 支持 Nexus「Mod manager download」：注册 nxm:// 后，链接会拉起程序并自动下载导入；程序已运行时通过命名管道转给现有窗口，不新开实例。
- 左栏游戏图标改为取自游戏目录里最大的 exe（取不到时回退首字母色块），图标按路径+时间缓存。
- GUI 支持自更新：设置页检查/更新，下载整包后逐文件替换并保留 `*.old` 备份，重启后清理；失败整体回滚，`data/` 不参与替换。
- 修复：GUI 进程原先不认识 `--post-update-cleanup`，重启后会当作普通启动（还占着数据目录锁）。现在启动前先清理，且不再抢锁；重启/CLI 改用它 `ArgumentList` 传参，避免安装目录结尾反斜杠吃掉引号。
- 新增 `--self-test-update`（配合 `RRM_UPDATE_API` 的 mock 源）可无人工点击验证整条更新链路。

## 0.2.1

- Release 现在同时提供桌面界面：`...-ui-selfcontained.zip`（自带运行时）与 `...-ui-frameworkdependent.zip`（需 .NET 8 Desktop 运行时）。
- 打包流程会先 `npm ci` 构建前端，并校验两个 UI 包里都有 `RRModManager.exe` 与 `wwwroot/index.html`。

## 0.2.0

桌面界面（WebView2 + Vue）进入可用状态：

- 无边框窗口：顶部空白带拖动、右上角浮动窗口按钮、内容内缩圆角面板。
- 左栏游戏入口：已注册游戏 + 预置的街霸 6（点一次选目录即按预设注册）。
- mod 库：导入压缩包/目录、勾选启用、↑↓ 调整加载顺序、部署、卸载、计划预览（冲突与阻塞）。
- 设置页：支持的游戏列表、是否预置到左栏、运行时与数据目录信息。
- 写操作改为后台任务：进度通过 `job.progress` 推送，UI 不卡；`--self-test-job` 可端到端自检。
- 数据仍为便携存储：默认 `<程序目录>/data`。

命令行（`rrm`）行为不变，新增 `nexus` 与 `update` 早前已发布；本版本发布资产仍只有 CLI 两个包，GUI 打包在计划中。

## 0.1.1

- 修复：`--post-update-cleanup` 被帮助判断提前拦截；帮助文本仍是旧的用户目录说明。
- 新增：`RRM_UPDATE_API` 可指向镜像/自建更新源。

## 0.1.0

首个可用版本：staging 库、事务化部署/卸载、manifest 与 journal 回滚、路径白名单、内置游戏预设、Nexus 集成、自更新。
