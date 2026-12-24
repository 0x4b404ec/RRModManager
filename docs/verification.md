# 测试与已知限制

## 跑测试

```powershell
dotnet test
```

全部 360 个用例应通过，耗时约 12 秒。

## 覆盖范围

| 主题 | 关键用例 |
|---|---|
| 路径安全 | `PathNormalizerTests`：`..`、盘符、非法字符、保留设备名、段尾空格/句点、越界解析 |
| 顶层目录判定 | `RootDetectorTests`：modinfo 在根/在下一层、同名目录、`natives` 唯一顶层目录不被剥、多顶层目录标记歧义、`.git`/`.vs`/git 元文件当垃圾忽略 |
| 元数据 | `ModInfoParserTests`：大小写、引号、注释、坏行；`CategoryMetadataTests`：modinfo category 目录/压缩包/Fluffy 导入持久化、`mods.list` 返回、旧 mods.json 从 modinfo 补读 |
| 导入 | `ImportTests`：目录/压缩包、id 幂等、zip-slip 拦截、受管路径外文件被忽略、压缩包直放 `Mods` 且不建 mod 文件夹、共享 `mods.json` 索引、旧 `meta.json` 迁移 |
| 计划 | `PlannerTests`：冲突裁决、外来文件阻塞/允许覆盖、收编、越界阻塞、缺失游戏目录 |
| 预设 | `GamePresetsTests`：id/别名唯一、模式与受管路径合法、REFramework 环境提示、SF6 根目录 pak 与 Tekken 8 三件套端到端部署/卸载 |
| 更新 | `UpdatesTests` / `UiUpdateTests`：semver 比较、CLI/UI 资产名映射、SHA256SUMS 解析、下载哈希校验、直连超时/建连失败/下载中途卡住时自动切换镜像、Release `digest` 与 SHA256SUMS 交叉校验、全部来源失败报告、单文件替换与回滚、UI 整包解出（跳过 `data/`）、整目录替换与 `.old` 备份/清理、替换失败回滚、下载/解包/替换进度事件 |
| Nexus | `NexusTests` / `NexusLinkTests`：DPAPI 凭据往返与篡改拒绝、搜索/文件/版本响应解析、**站点号→全局 id 解析**、**nxm file id 与文件版本匹配/未知时回退**、免费下载键透传、401/403/429/404 映射、下载落盘、下载→导入→启用全链路；nxm:// 链接解析（key/expires、无 key、缺 file 段、非法输入） |
| 桌面桥 | `ProtocolTests` / `ModsRpcEnhancementTests` / `SerializationTests`：JSON-RPC 成功/未知方法/应用错误带退出码/通知无响应/坏 JSON/参数透传；`app.info`、`games.list`、`mods.list` 启用标记（含不带 gameKey 的按游戏启用状态）、只返回 `fileCount`/SF6 `characters` 不下发 `files`、`mods.enable`、`mods.enableMany` 批量启用/禁用、`mods.preview` 返回本地虚拟主机 URL、`mods.import`→`deploy.run`→`purge.run` 全链路（含进度作用域）、阻塞项以错误返回；`mods.conflicts` 只报告跨合集同目标路径重叠；`JsonIo.WriteFile` 流式原子写盘、`ManifestStore` 大小写不敏感往返 |
| 并发与进度 | `ActivityAndLockTests`：同一数据根二次加锁被拒、不同根互不影响、持锁时写命令退出 3 而只读命令仍可用、部署/导入/卸载的进度事件与 stderr 输出 |
| 执行 | `DeployTests`：**部署→卸载后目录树哈希逐字节复原**、覆盖后还原、幂等部署、第三方改动保护、崩溃回滚、哈希单调性 |
| CLI | `CliTests`：端到端流程、预设注册与覆盖、`--all` 跳过不适配的 mod、`version` 输出、`--post-update-cleanup` 无需命令即可执行、阻塞返回 3、未知命令返回 2、`--dry-run` 不落盘 |
| 前置组件 | `PrerequisiteTests`：stable 分游戏资产映射、SF6 使用稳定版专用 `SF6.zip` 且只解压 `dinput8.dll`、`re2_fw_config.txt` 合并开启 `LooseFileLoader_Enabled` 且保留其它键、半包自动重下、安装锁占用时快速失败、清理全部 REF 痕迹且保留 mod、清理幂等、只有残留时可清理、游戏运行中拒绝清理 |
| 进程保护 | `GameProcessGuardTests`：进程路径必须在游戏目录内、旧快照必须重新检查、游戏运行中拒绝 `mods.enable` 与 `deploy` |
| Unity/BepInEx | `PluginModeTests` / `BepInExTests`：根 DLL、`plugins/`、`BepInEx/` 映射；BepInEx 安装/版本识别/清理保留 plugins；运行中拒绝安装 |
| SF6 贴图扩展 | `Sf6TextureRewriteTests`：`.tex.143230113` 目标路径改写为 `.tex.241101895`、同 mod 新旧同路径时新扩展优先、部署/卸载 |
| SF6 CMD 修复（Fluffy 兜底） | `Sf6CmdFixTests`：旧 CRC 字段原地更新、幂等、仅限 SF6 model CMD 路径；部署读取源包后写修复后内容，manifest 记录修复后哈希，再次 plan 无需重写，卸载正常 |
| SF6 只读 PAK 与修复对齐 | `Sf6PaksTests` / `Sf6FixesTests` / `Sf6DeployFixTests`：KPKA v4 stored/deflate/zstd 读取与越界拒绝、参考 CMD/其他角色 fallback、RSZ 6 条迁移与 proof 确认、2023 CMD 布局转换、allow-list CRC 与 stale 告警、TEX mip 修复、swatch 重建、mod patch PAK 内部迁移（原条目字节不变）、部署后 manifest 哈希/幂等/卸载、游戏 PAK 哈希不变 |
| 标题/描述翻译 | `TranslationServiceTests` / `ProtocolTests`：中英判定、MyMemory 请求与错误、450 字符分块、按 mod 字段缓存跨实例复用、源文变化失效、删除 mod/合集清理、旧扁平缓存丢弃 |
| 删除游戏 | `ProtocolTests`：`games.remove` 清空 `state/<game>` 与左栏隐藏状态，保留 mod 库 |
| 备份清理 | `BackupCleanupTests`：manifest/journal 引用的备份保留，孤儿备份与半包 `.tmp` 删除 |
| 预览图清理 | `FluffyScannerTests`：删除 mod 时清理 `data/cache/previews` 下不再被索引引用的预览图 |
| MOD 预览图 | `FluffyScannerTests`：`Images/` 首图自然排序兜底、压缩包预览提取、旧目录 mod 按需补提取 |
| SF6 Slots Loader | `SlotsLoaderTests`：官方 pinned zip 安装与清单、哈希不符/路径越界/缺 REFramework 拒绝、直连挂起走镜像下载、冲突不落盘且确认后备份覆盖、卸载只删未修改文件并保留用户数据、外部修改/版本更新检测、游戏运行中拒绝 |
| SF6 额外服装槽位 | `SlotsCharacterMapTests` / `OutfitSlotTests` / `SlotsRpcTests`：32 角色映射与路径 esf 提取、单/多角色分支、纯 pak 拒绝、旧贴图扩展改写、合集选项覆盖顺序、SF6 修复管线调用、同名 RRM 更新/非 RRM 拒绝、非法名称拒绝、外部修改拒绝卸载、`outfits.json` 状态（loaded/pending/modified/notInLast）、普通启用状态独立、loader 未装/运行中拒绝、RPC 结构；`purge` 同时清理 RRM 槽位（无 manifest 也可清理）、保留并提示外部修改槽位、保留 loader 文件、`purge.run` 返回槽位摘要 |

## 性能基线（本机测量）

- WebView2 环境创建约 `0.15s`，`EnsureCoreWebView2Async` 约 `2.0s`；
- 导航到页面脚本启动约 `2.3s`，前端首屏 RPC（并行后）约 `77ms`；
- 启动页从 Form 初始化到 `__rrmReady` 约 `4.4–5.2s`（WebView2 首次加载占主要部分）；
- 大库刷新（40 mod × 1500 文件，合成数据）：`mods.list` 改为汇总字段后连续刷新 5 次，宿主私有内存稳定约 `60–67MB`，渲染器 JS 堆约 `3–4MB`（此前单次响应约 6MB，刷新后有持续增长）；
- 大部署（单 mod 2500 文件，合成数据）：启用+部署约 10 秒，期间页面每 300ms 心跳响应约 `5ms`、无渲染器阻塞（修复前约 29 秒且主线程阻塞约 25 秒）；
- 连续启用（6 mod × 1500 文件，合成数据）：宿主私有内存启用后稳定在约 `42–55MB`，不随启用次数阶梯上涨；12 mod 各带 1MB 预览图时渲染器 JS 堆稳定约 `3–8MB`（修复前约 `2.6→20.8MB` 持续累积）；
- UI Release：框架依赖版约 `2.3MB`，自包含版约 `74MB`。

`--self-test` 日志会输出 `stage …` 与 `timings=…`，可用于后续对比。

## 手工验证（未自动化）

**桌面界面**：有免人工点击的自检——`RRModManager.exe --self-test --root <临时目录>`（首屏 + 窗口按钮）与 `--self-test-job --route /game/re4/mods`（真实发起 deploy.run，校验进度通知与 job.done，本机已验证）。仍需人工看的是布局、计划弹窗排版，以及拖动/双击最大化手感。

**发布与自更新**：CI 出包已在 `v0.1.0` / `v0.1.1` 上实跑通过（两个 zip + `SHA256SUMS.txt`，`update --check` 跨版本返回 10）；`rrm update` 的完整链路（检查 → 下载 → 校验 → 替换 → 自动重启 → 清理 `.old`）用本地 mock 源验证通过。

**更新下载网络与镜像回退**：本机到 GitHub Release CDN（`release-assets.githubusercontent.com`）连接无响应（curl 25 秒 0 字节超时），直连 GitHub 资产表现为下载卡在 0%。已改为直连失败/超时后自动走内置镜像（`gh-proxy.com`、`ghproxy.net`），并由单测覆盖建连超时、下载中途无进度、校验文件与 `digest` 不一致、全部来源失败等路径。真实发布包升级仍需在有界面网络下走一次确认：

1. 从旧正式版设置页点更新，直连等待约 12 秒后自动切镜像并继续下载，进度显示镜像来源；
2. 校验、解包、替换完成后出现「重启生效」，重启后版本号正确；
3. 正常网络下应直连成功、不经过镜像；若所有来源都失败，应显示明确错误而不是一直卡在 0%。

**SF6 前置与松散加载**：稳定版专用 `SF6.zip` 下载链路已用 stub HTTP 单测覆盖（从 `praydog/REFramework` latest release 选择 `SF6.zip`，只安装 `dinput8.dll`）。请在正常网络下用 SF6 实机确认：

1. mod 库点「为本游戏安装」成功后，游戏根目录出现 `dinput8.dll`；
2. `re2_fw_config.txt` 里 `LooseFileLoader_Enabled=true`；
3. 启动游戏按 `Insert` 能看到 REFramework 菜单，LooseFileLoader 显示已启用；
4. 启用一个 `natives` 类 mod 后重启游戏，确认模型/贴图变化。

**Unity/BepInEx（通用插件模式）**：插件路径映射与 BepInEx 安装/清理已用单测和 fake HTTP 覆盖；真机需确认：

1. 注册一个标记 `RequiresBepInEx` 的 Unity 游戏后，设置页出现 BepInEx 运行环境，未安装时 mod 库显示缺少 BepInEx；
2. 安装后游戏根目录出现 `winhttp.dll`、`BepInEx/core/`，`BepInEx/plugins` 存在；
3. 导入只含 `Mod.dll` 的压缩包，启用后部署到 `BepInEx/plugins/Mod.dll`，游戏内插件生效；
4. 更新/清理 BepInEx 后 `BepInEx/plugins` 与 `config` 保留。

**REFramework 清理**：单测覆盖删除清单、保留 mod、幂等与运行中拒绝；真机需确认：

1. 设置页每个游戏行出现「清理」，手动安装/只有残留时先弹列表、再弹一次“无法确认来源”；
2. 清理后 `dinput8.dll`、`re2_fw_config.txt`、`reframework/` 与 `data/prerequisites/<game>/` 都不存在；
3. `Games/<game>/Mods` 与游戏 `natives` 文件仍在；
4. 重新安装 REFramework 能正常下载并恢复状态。

**游戏运行中保护**：单测覆盖进程路径匹配与 `mods.enable`/`deploy` 拒绝；真机需确认：

1. 启动游戏后进入 mod 库，顶部出现「游戏正在运行」，开关/卸载/合集应用置灰；
2. 关闭游戏后 2–3 秒内提示消失、开关恢复；
3. 游戏运行中执行 `rrm enable <mod> --game <key>` 返回退出码 3，而不是改启用集合。

**自更新重启**：新进程命令已用临时目录验证（等待旧 PID、清理 `*.old`、继续启动 UI）。真机还需确认：

1. 点「重启生效」后旧窗口关闭、新窗口自动出现，版本号已更新；
2. 开启「关闭到托盘」时也能真正退出并重启；
3. 用 `--root` 启动时，重启后数据根与 `Games` 路径不变。

**合集选择器尺寸**：真机悬停不同尺寸预览图，弹窗高度与宽度保持不变；图片在固定 256px 区域内 `object-contain` 显示，无预览图时占位高度一致。

**自更新进度与并发安装**：进度事件由单测覆盖（下载/解包/替换），界面需在真实网络下走一次 0.5.2 → 0.5.3：

1. 下载阶段显示 `已下载 / 总大小 · 百分比`，校验/解包/替换显示阶段文字；
2. 更新中切到 mod 库再回设置页，进度仍在且按钮保持禁用；
3. 替换完成后出现「重启生效」，重启后版本号正确；
4. 打开两个窗口同时点 REFramework 安装，第二个应立即提示“正在下载或安装”，不再出现 `file is being used by another process`。

**SF6 Slots Loader 与额外服装槽位**：Loader 安装/冲突备份/卸载安全与槽位合成/状态读取均由单测覆盖；真实官方 zip 下载已验证镜像回退可达，仍需在真机网络与游戏里确认：

1. 设置页安装 SF6 Slots Loader（已有 REFramework），重启游戏后选人界面/竞技场设置出现槽位；
2. MOD库选择单 mod 与合集选项「安装为服装槽位」，确认 `reframework/costume_mods/<Character>/<OutfitName>/` 写入、`outfits.json` 重启后匹配显示「已加载」；
3. 同名 RRM 槽位更新、卸载、外部改文件时拒绝卸载均符合预期；`costume_mods` 中手工放置的其他服装与 `SF6_Costumes_Data` 配置保留。

**Nexus 下载**：真实下载需要你的 API key（且 Premium/免费行为不同），本机只用匿名搜索验证了接口形状，下载/导入/启用链路是 stub 单测覆盖。请用真实 key 跑一次 `rrm nexus install <game> <modId>`，确认：

1. `nexus status` 有效；
2. 下载的包被导入并出现在 `rrm list`；
3. 免费账号无下载键时报的是 403 提示，而不是别的错误。

**预设路径**：`sf6`（pak 在游戏根目录）、`tekken8`（`Polaris/Content/Paks/Mods`）、`re9`（`pak_mods/`）的路径来自社区 mod 安装指南，本机没有这些游戏。首次使用前请先 `rrm plan` 核对目标路径，确认后再 `deploy`。

**7z / rar 读取**：本机没有 7z/RAR 打包工具，自动化只覆盖 zip。读取走 SharpCompress 的 `ArchiveFactory`，需要人工确认：

1. 用任意工具压一个含 `natives/` 的 `.7z`；
2. `rrm import xxx.7z --game <key>`，确认文件数与 `modinfo.ini` 解析正常；
3. 同样步骤换 `.rar` 再验一次。

## M1 边界

- 不生成/改写 `.pak` 内容；SF6 这类"根目录 `*.pak`"的游戏会按加载顺序改名为 `re_chunk_000.pak.patch_NNN.pak`，manifest 记录映射，卸载时删除。
- 卸载后会从被删文件所在目录向上清理空目录，停在游戏根目录。
- 无 profile；`import-fluffy` 只按 `modinfo.ini` 拆分导入 mod，不迁移 Fluffy 的启用状态/配置。
