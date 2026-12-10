# 更新记录

## 0.2.2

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
