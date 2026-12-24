# 更新记录

## 0.5.16

正式版，修复每启用一个 mod 内存增长，并让「卸载全部」/`rrm purge` 同步卸载 RRM 管理的服装槽位。

- 内存优化：部署规划哈希改用池化缓冲，避免每个文件 128KB LOH 分配；`manifest`/状态 JSON 流式原子写入、大小写不敏感字典直读、提交复用计划字典并复用未变化条目；`PathNormalizer`、`Sf6FixPipeline.IsCandidate` 与事务日志追加减少临时分配；大任务结束后回收并压缩 LOH。
- 预览图：`mods.preview` 改为返回本地虚拟主机 `rrm-preview.local` URL（映射 `data/cache/previews`），前端只保留当前详情项；12 mod × 1MB 预览场景下渲染器 JS 堆稳定约 `3–8MB`。
- 卸载全部：GUI「卸载全部」与 CLI `rrm purge` 批量卸载 RRM 管理的 SF6 服装槽位（无普通部署 manifest 也可清理）；外部修改/含额外文件/路径异常或删除失败的槽位跳过保留并提示；`purge.run`/CLI JSON 新增 `slotsRemoved`、`slotsPreserved`、`slotWarnings`；不卸载 Slots Loader、REFramework 或非 RRM 槽位。
- 测试：**360/360 通过**。

## 0.5.15

正式版，修复内存持续上涨与多 mod 启用后界面未响应问题。

- 内存优化：`mods.list` 不再下发完整 `files` 清单，改为返回 `fileCount` 与 SF6 `characters`（后端按 `esfNNN` 计算）；JSON-RPC 响应改为流式写出，避免构建整棵 `JsonNode` 临时树；MOD 合集预览改为悬停按需加载并限制缓存 12 张；冲突结果在 mod 库文件摘要未变时复用。
- 响应优化：部署进度 `job.progress` 按约 150ms 节流（阶段切换与结束补发最后一条）；MOD 列表的角色、副标题、版本、导入时间、大小改为 computed 缓存，启用/卸载去掉部署前多余的列表刷新。
- 批量启用：新增 `mods.enableMany`，合集多选项一次变更只做一次游戏运行检查和一次 `selection.json` 写入。
- 其余：删除前端重复的 `characters.ts` 角色映射；同步更新 UI/验证文档。
- 测试：**354/354 通过**。

## 0.5.14

正式版，细化 MOD 列表的安装方式标识与槽位安装提示。

- MOD 列表状态徽章由「已启用/未启用」改为实际安装方式：普通启用显示「替换安装」，存在 RRM 管理槽位显示「槽位安装」（待重启/不在上次结果/文件被修改也算），两者同时存在时同时显示；都没有显示「未启用」。
- 存在槽位安装的行同样显示左侧 4px 主题色竖条与轻微染色；顶部「已启用」统计改为普通启用与槽位安装的并集；冲突资源中的其他 mod 状态同步显示实际安装方式。
- 测试：**352/352 通过**。

## 0.5.13

正式版，优化 HOME 与 MOD 库信息展示、冲突可视化，并将设置页组件改为按游戏统一管理。

- 设置页：将「前置组件」「BepInEx 运行环境」「SF6 Slots Loader」合并为单栏「游戏组件」区域，顶部为已注册游戏下拉选择器；按所选游戏平铺显示 REFramework / FirstNatives、BepInEx（需要时）与 SF6 Slots Loader（仅 SF6）；「检查更新」只检查当前游戏；「支持的游戏」中的「显示在左栏」改为「启用」，开关行为不变。
- HOME 页：统计卡片只保留大号数值与短标题，说明文字改为悬浮提示；游戏卡片统一圆角徽章，按颜色区分 PAK / 松散文件 / BepInEx / 基础，状态统一为就绪绿 / 警告黄 / 缺失红；新增绿色「已启用 N 个 Mod」徽章并修正首页按游戏读取启用状态。
- MOD 库列表：每行改为三层信息——名称 + 更醒目的实心主色「合集」徽章 + 启用状态；角色标签 + 插槽 + 格式 + 大小；版本（缺失显示「版本未知」）+ 最后导入时间 + 冲突徽章。
- 冲突可视化：新增只读 `mods.conflicts` 计算全库跨合集同目标路径重叠（同合集内部不算冲突）；列表行显示红色「冲突」徽章；详情栏新增「冲突资源」区块，高亮冲突资源路径并列出冲突的其他 mod/合集及启用状态，已启用冲突优先排序。
- 空详情引导：未选中 mod 时显示预览占位与引导面板，说明可查看预览、选项、角色/插槽、版本、导入时间、冲突与安装/卸载。
- 新增 `--success` / `--info` / `--violet` 语义色令牌，自动适配明暗主题。
- 测试：**352/352 通过**。

## 0.5.12

正式版，新增 SF6 Slots Loader 与额外服装槽位、角色筛选，并优化更新下载与 REFramework 前置。

- SF6 Slots Loader：设置页新增状态卡片，支持官方固定版本 `1.42.0.1` 完整包（镜像回退下载、本地官方 zip 安装）、更新、卸载与冲突文件备份后覆盖；卸载只清理 RRM 写入且未被外部修改的文件，保留服装槽位与配置。
- SF6 额外服装槽位：MOD库新增「服装槽位」管理弹窗与「安装为服装槽位」；按文件路径 `esfNNN` 识别角色（多角色可选单一分支），按合集选中项顺序合成 `natives` 并运行 SF6 修复管线，写入 `reframework/costume_mods/<Character>/<OutfitName>/`；支持编辑槽位名、同来源多槽位、同名 RRM 槽位确认后更新、外部修改拒绝卸载与只读 `outfits.json` 状态展示。
- 角色识别与筛选：SF6 优先按文件路径 `esfNNN` 映射角色，无法识别时回退 `modinfo.category`；MOD库新增单选角色下拉（全部角色数量、动态角色及数量、未知角色），与关键词搜索按 AND 组合，合集按任一成员匹配；插槽解析新增 `outfit01 → C1` 等 `outfit` 前缀规则。
- SF6 REFramework：改为从 `praydog/REFramework` 最新 stable release 下载稳定版专用 `SF6.zip`，不再走 nightly；移除 nightly 渠道提示。
- 更新下载：直连 GitHub 连接超时或下载无进度时自动切换镜像（`gh-proxy.com`、`ghproxy.net`），使用连接/无进度超时避免卡死，并支持 Release `digest` 与 `SHA256SUMS.txt` 交叉校验。
- 文档：新增 SF6 Slots Loader 集成设计与实施计划文档，更新 UI、验证、使用文档与 README。
- 测试：**350/350 通过**。

## 0.5.11

正式版，对齐 SF6 修复能力并重做 MOD 库三栏界面。

- SF6 修复对齐 Fluffy v3.084 与 Slotsloader：忽略 `.git/`、`.vs/` 等垃圾目录与元文件；部署时按 RSZ 映射修复旧版 CMD CRC；只读游戏基础/DLC PAK 获取参考 CMD、proof 与当前色板，新增 RSZ 类型签名迁移、2023 版 CMD 布局转换、allow-list CRC 升级、贴图 mip 表修复、选人界面 swatch 重建与 mod patch PAK 内部签名迁移。不安装 Slots Loader、不做额外服装槽位，不写游戏 PAK。
- MOD 库重做：标题 `MOD库`；列表仅保留名称（副标题 `角色名 - 插槽 - 压缩包格式 - 大小`）与更多操作，删除启用开关、版本/文件/大小列和悬停预览；统一解析 modinfo `category` 与 `C+数字` 插槽，旧数据自动补读；删除版本展示与更新检查。
- 启用标识与操作：已启用行（合集任一成员已启用）左侧显示 4px 主题色圆角竖条并叠加轻微染色，未启用行降低对比度；详情栏底部安装/卸载互斥只显示一个（合集修改勾选后可直接安装更新）。
- 三栏「列表 | 选项 | 详细信息」：默认不选中；单 mod 中间栏显示一条取 `modinfo.ini` `name` 的选项（缺失回退显示名）；合集选项树内联，二级选项可再次点击取消；≥1024px 三栏等分，<1024px 纵向堆叠，无横向滚动。
- 全局细窄圆角滚动条默认隐藏，悬停可滚动容器时显示，自动适配明暗主题；移除游戏页二级侧栏「mod 库 / 部署状态」。
- 测试：**301/301 通过**。

## 0.5.11-test.4

> 测试版（GitHub prerelease），完善 MOD 库单 mod 选项展示、启用标识与安装/卸载按钮状态；不会成为 `/releases/latest`。

- 单 mod 中间栏改为单条选项行，文本取 `modinfo.ini` 的 `name`（缺失回退当前显示名）；普通目录/压缩包与 Fluffy 单 mod、合集均持久化 `VariantName`，旧数据自动补读；详情标题与合集选项标签同步使用。
- MOD 库列表新增启用标识：已启用行（合集任一成员已启用）左侧显示 4px 圆角主题色竖条（`--primary`）并叠加轻微主题色背景；未启用行无竖条且文字降低对比度；选中高亮与悬停保留。
- 详情栏底部安装/卸载互斥仅显示一个：单 mod 未启用显示「安装」、已启用显示「卸载」；合集未安装或当前勾选与已启用集合不一致时显示「安装」（可直接更新选择），已安装且勾选一致或清空勾选时显示「卸载」。
- 测试：**301/301 通过**。

## 0.5.11-test.3

> 测试版（GitHub prerelease），对齐 Slotsloader 的 SF6 修复能力并重做 MOD 库三栏界面；不会成为 `/releases/latest`。

- SF6 修复对齐 Slotsloader：只读基础/DLC PAK 读取参考 CMD、proof 与当前色板；新增 RSZ 类型签名迁移（6 条，proof 确认）、2023 版 CMD 布局转换、allow-list CRC 升级、贴图 mip 表修复、选人界面 swatch 重建，以及部署的 mod patch PAK 内部 RSZ 签名迁移。
- 不接入额外服装槽位与 Slots Loader 安装；不做 Replace original 与游戏 PAK 写入，游戏 PAK 只读。
- MOD 库重做：标题改为 `MOD库`；列表删除启用开关、版本/文件/大小列与悬停预览，只保留名称（副标题：`角色名 - 插槽 - 压缩包格式 - 大小`）与更多操作；副标题解析 modinfo `category` 与 `C+数字` 插槽，旧 mod 自动补读。
- 合集选项改为页面内三栏「列表 | 选项 | 详细信息」：默认不选中；单 mod 显示只读选项文件并默认高亮第一项；合集二级选项可再次点击取消；右侧详情底部提供「安装/卸载」，顶部改为「卸载全部」；≥1024px 三栏等分，<1024px 纵向堆叠，全程无横向滚动。
- 删除版本展示与 mod 更新检查逻辑（`mods.checkUpdates`、「检查更新」按钮、版本列与更新提示）；游戏页移除二级侧栏「mod 库 / 部署状态」入口。
- 全局细窄圆角滚动条：默认隐藏，悬停可滚动容器时显示，自动适配明暗主题。
- 测试：**301/301 通过**。

## 0.5.11-test.2

> 测试版（GitHub prerelease），补齐 Fluffy v3.084 垃圾目录忽略并整理 SF6 开发文档。

- 导入/扫描时忽略 `.git/`、`.vs/` 目录以及 `.gitignore`、`.gitattributes` 等元文件，对齐 Fluffy v3.084。
- 新增 [docs/sf6-development.md](docs/sf6-development.md)：SF6 预设、REFramework nightly、deploy 模型、贴图扩展/CMD CRC 修复、PAK 处理、测试与维护流程。
- 测试：**284/284 通过**。

## 0.5.11-test.1

> 测试版（GitHub prerelease），验证 SF6 旧 CMD 文件 CRC 修复；不会成为 `/releases/latest`。

- SF6 部署时自动修复旧版 CMD（`natives/stm/product/model/**/*_cmd*.user.2`）：按内置 RE_RSZ `rszsf6.json` 映射重算 InstanceInfo/UserdataInfo 的 CRC 哈希，行为对齐 Fluffy v3.081；只处理 loose 文件，PAK 不处理。
- 只改 CRC 字段，不改变文件长度/布局；部署计划会提示修复的文件数，manifest 记录修复后哈希，重复部署不会重复重写。
- 新增 `Sf6CmdFix` 测试（CRC 原地修复、幂等、路径限定、部署/重规划/卸载）；本地用 Cammy Ult Freyna C2 Swap 压缩包验证 12 个 CMD 全部修复。
- 测试：**283/283 通过**。

## 0.5.10

正式版，新增 mod 库悬停预览与 `Images/` 首图支持。

- mod 库条目悬停约 350ms 后显示 240px 预览浮窗，靠近鼠标并自动限制在窗口内；合集优先取已启用变体的图，没有则找任一成员。
- 预览图新增兜底：取 mod 根目录 `Images/` 第一张图片（大小写不敏感、自然排序，支持 jpg/jpeg/png/webp/gif）。
- 旧 mod 缺少 `PreviewFile` 时，悬停查看会按需从来源压缩包或 `Mods/<id>/files` 提取一次并缓存，无需重新导入。
- 测试：**280/280 通过**；Web / App Release 构建与 `--self-test` 均通过。

## 0.5.10-test.1

> 测试版（GitHub prerelease），验证 mod 库悬停预览与 Images 首图；不会成为 `/releases/latest`。

- mod 库条目悬停约 350ms 后显示 240px 预览浮窗，靠近鼠标并自动限制在窗口内；合集优先取已启用变体的图，没有则找任一成员。
- 预览图新增兜底：没有 modinfo/根目录截图时，取 mod 根目录 `Images/` 第一张图片（大小写不敏感、自然排序，支持 jpg/jpeg/png/webp/gif）。
- 旧 mod 缺少 `PreviewFile` 时，悬停查看预览会按需从来源压缩包或 `Mods/<id>/files` 提取一次并缓存，无需重新导入。
- 测试：**280/280 通过**。

## 0.5.9

正式版，修复更新重启/退出时 WebView2 卡住导致的黑屏或残留进程。

- 更新重启和正常退出都增加 5 秒后台退出看门狗：窗口已关闭但 WebView2/NotifyIcon 的 Dispose 卡住时强制结束进程。
- `post-update` 日志记录旧进程是否在 15 秒内退出，便于确认更新重启是否卡在旧实例。
- 测试：**277/277 通过**；Web / App Release 构建与 `--self-test` 均通过。

## 0.5.9-test.1

> 测试版（GitHub prerelease），验证更新重启/退出的进程退出看门狗；不会成为 `/releases/latest`。

- 更新重启和正常退出都增加 5 秒后台退出看门狗：窗口已关闭但 WebView2/NotifyIcon 的 Dispose 卡住时强制结束进程，避免黑屏阻塞或残留 `RRModManager.exe`。
- `post-update` 日志记录旧进程是否在 15 秒内退出，便于确认更新重启是否卡在旧实例。
- 测试：**277/277 通过**。

## 0.5.8

正式版，包含批量备注翻译、默认深色主题，并移除 Hollow Knight 支持。

- 启用选项弹窗新增「翻译全部备注」：批量翻译当前合集全部非 Dummy 选项的描述，跳过已缓存/中文内容；首次确认，显示进度，可停止，单条失败继续。
- 新配置默认深色主题；已有显式主题设置不变，「跟随系统 / 浅色 / 深色」仍可切换。
- 移除 Hollow Knight: Silksong 预设、Steam/Nexus 元数据及文档/测试引用；通用 `plugins` 部署与 BepInEx 运行环境保留给其他 Unity 游戏。
- 测试：**277/277 通过**；Web / App Release 构建与 `--self-test` 均通过。

## 0.5.8-test.2

> 测试版（GitHub prerelease），验证默认深色与移除 Hollow Knight 支持；不会成为 `/releases/latest`。

- 新配置默认主题改为深色；已有 `data/config/ui.json` 里的显式浅色/深色/跟随系统设置保持不变，设置页仍可切换三种主题。
- 移除 Hollow Knight: Silksong 内置预设及其 Steam/Nexus 元数据、文档和测试引用；通用 `plugins` 部署与 BepInEx 运行环境保留给其他 Unity 游戏。
- 测试：**277/277 通过**。

## 0.5.8-test.1

> 测试版（GitHub prerelease），验证启用选项的批量备注翻译；不会成为 `/releases/latest`。

- 启用选项弹窗左侧顶部新增「翻译全部备注」：批量翻译当前合集所有非 Dummy 选项的描述，包括折叠和筛选外的选项。
- 首次批量翻译单独确认；显示 `已处理/总数` 进度，可随时停止，单条失败继续处理其余项并在结束后汇总。
- 批次只写描述字段缓存；有描述译文时悬停默认显示译文（标题保持原文），仍可切换「原文」。
- 已缓存或主要是中文的备注由现有缓存/中文判定跳过，重复点击只处理未完成项。

## 0.5.7

正式版，修复更新重启后的首启空白，并补齐预览/更新缓存清理。

- 修复应用内更新重启后第一次启动窗口空白：`index.html` 带版本查询参数，避免 WebView2 复用旧页面缓存；启动页等待页面就绪最多 20 秒，超时显示错误而不是淡出成空白；WebView2 初始化遇到旧进程残留时自动重试。
- 启动阶段、`--post-update-cleanup`、页面就绪/超时和致命错误写入 `data/logs/ui.log`，便于定位首启问题。
- 更新重启后的新进程清理 `data/updates` 下载与解包临时目录。
- 删除 mod/合集时清理 `data/cache/previews` 中不再被索引引用的预览图。
- 测试：**278/278 通过**；Web / App Release 构建与 `--self-test` 均通过。

## 0.5.7-test.1

> 测试版（GitHub prerelease），验证更新重启首启、临时目录与预览缓存清理；不会成为 `/releases/latest`。

- 修复应用内更新重启后第一次启动窗口空白：`index.html` 带版本查询参数，避免 WebView2 复用旧页面缓存；启动页等待页面就绪最多 20 秒，超时显示错误而不是淡出成空白。
- 启动阶段、`--post-update-cleanup`、页面就绪/超时和致命错误写入 `data/logs/ui.log`，便于定位首启问题。
- 更新重启后的新进程清理 `data/updates` 下载与解包临时目录。
- 删除 mod/合集时清理 `data/cache/previews` 中不再被索引引用的预览图。
- 测试：**278/278 通过**。

## 0.5.6

正式版，汇总 `0.5.6-test.1` 到 `0.5.6-test.10` 的验证内容。

- **Hollow Knight: Silksong**：新增 Steam `1030300` / Nexus `hollowknightsilksong` 预设与 `plugins` 部署模式；根目录 DLL、`plugins/` 和已有 `BepInEx/` 路径统一进 `BepInEx/plugins`。
- **BepInEx 5 运行环境**：支持安装、手动安装版本识别、更新与清理，保留 `plugins`、`config`、`patchers`；设置页与 mod 库缺前置提示同步。
- **SF6 贴图修复**：部署时把旧 `.tex.143230113` 自动改写为当前 `.tex.241101895`；同一 mod 同时带新旧扩展时优先使用新扩展。
- **翻译**：启用选项的标题/描述可英文→简体中文，首次使用确认联网；译文按游戏 + mod + 字段缓存，下次默认显示译文，删除 mod/合集时自动清理。
- **概览页**：品牌欢迎区、游戏/mod/已启用/库体积统计、游戏卡片网格和状态徽标；空状态可直接去设置添加游戏。
- **目录缺失处理**：启动提示改为应用内对话框，可选择重选目录、删除游戏或稍后；游戏页也提供删除入口。删除会清空选择/manifest/journal，保留 mod 库、预览和译文。
- **界面修复**：mod 列表固定列宽，标题和次级信息单行省略，最小窗口不横向滚动；已添加游戏也可从「显示在左栏」取消。
- **备份清理**：设置页「存储维护」显示 `data/backup` 占用与可清理量；只删除不再被 manifest/journal 引用的备份和半包 `.tmp`，卸载、恢复、删除游戏后自动清理一次。
- **更新与重启**：测试版可检查后续测试版；自更新「重启生效」会等待旧实例退出、清理 `.old` 并自动启动新版本。
- 测试：**277/277 通过**；Web / App Release 构建与 `--self-test` 均通过。

## 0.5.6-test.10

> 测试版（GitHub prerelease），概览页标题文案调整；不会成为 `/releases/latest`。

- 概览页欢迎区标题由「你的 mod 控制台」改为「控制台」，保留品牌小字和动态摘要。

## 0.5.6-test.9

> 测试版（GitHub prerelease），验证概览页新布局；不会成为 `/releases/latest`。

- 概览页重做：品牌欢迎区 + 四项统计（游戏 / mod / 已启用 / 库体积）+ 游戏卡片网格。
- 游戏卡片显示游戏图标、部署模式、目录和状态徽标（目录缺失 / REFramework 缺失或需更新 / 松散加载未开启 / BepInEx 缺失）。
- 库体积按压缩包去重，Fluffy 合集共享包只算一次。
- 空状态增加插画式引导和「去设置添加」按钮；明暗主题一致，最小窗口不横向滚动。

## 0.5.6-test.8

> 测试版（GitHub prerelease），验证目录缺失时的游戏删除；不会成为 `/releases/latest`。

- 启动时目录缺失提示改用应用内弹窗，可选择「重新选择目录 / 删除游戏 / 稍后」，不再弹原生 MessageBox。
- 游戏页在目录缺失提示里新增「删除游戏」，确认框使用应用内样式；公共确认框抽到 `ConfirmDialog.vue`，mod 库、游戏页和启动提示共用。
- 删除游戏会注销配置并清空 `state/<game>/`（启用集合、manifest、journal 和事务目录），同时清理该游戏的左栏隐藏状态。
- 本地 mod 库、预览和译文缓存保留；重新添加同一游戏后 mod 还在，但需要重新启用。
- 目录缺失时无法 purge，已部署文件不会由删除操作自动清理。

## 0.5.6-test.7

> 测试版（GitHub prerelease），验证翻译缓存默认显示与删除清理；不会成为 `/releases/latest`。

- 译文缓存改为按 `游戏 + mod + 字段` 保存，记录源文哈希和目标语言；标题和描述都有有效缓存时，打开启用选项弹窗默认显示译文，可切换「原文」。
- 源文变化（标题/描述更新或重命名）后旧缓存自动失效，重新翻译会覆盖该字段。
- 删除单个 mod 时清理该 mod 的译文；删除合集时清理全部成员；停用、卸载和 purge 保留缓存。
- 缓存查询只读本地文件，不触发网络；首次翻译仍需确认联网。旧版扁平缓存无法按 mod 清理，升级后直接丢弃重建。

## 0.5.6-test.6

> 测试版（GitHub prerelease），验证 mod 列表在最小窗口下不再横向滚动；不会成为 `/releases/latest`。

- mod 列表改为固定列宽：版本、文件、大小、操作列定宽，名称列占剩余宽度。
- 名称标题和灰色次级信息改为单行省略，悬停可看完整文本；超长合集名和启用选项列表不再撑宽表格。
- 窗口缩到最小 `1100×700` 时，名称列变窄但不会出现横向滚动条。

## 0.5.6-test.5

> 测试版（GitHub prerelease），验证左栏游戏图标可隐藏；不会成为 `/releases/latest`。

- 设置 →「支持的游戏」的「显示在左栏」现在对已添加的游戏也可取消：取消后只隐藏左栏图标，游戏注册、mod 库和部署不受影响，重新勾选即可恢复。
- 已添加游戏的隐藏状态保存到 `data/config/ui.json` 的 `hiddenRailGames`；旧配置没有该字段时保持全部显示。

## 0.5.6-test.4

> 测试版（GitHub prerelease），验证启用选项的标题/描述翻译；不会成为 `/releases/latest`。

- 启用选项弹窗的标题和描述新增「翻译」：英文 → 简体中文，翻译后可切换「原文 / 译文」；文本主要是中文时不显示按钮。
- 启用选项右侧的 mod 名最多 2 行、描述最多 8 行，过长以省略号结尾，悬停可看完整文本。
- 使用 MyMemory 免费接口，不需要 API key；首次点击会提示“文本将通过 MyMemory 在线翻译”，确认后才发请求。
- 长描述按段落和 450 字符分块翻译；结果缓存到 `data/cache/translations.json`，再次查看同一文本不再请求。
- 翻译失败只显示错误，不影响选项勾选和启用/禁用 mod。

## 0.5.6-test.3

> 测试版（GitHub prerelease），验证“测试版可更新到后续测试版”；不会成为 `/releases/latest`。

- 当前版本是预发布（如 `0.5.6-test.x`）时，更新检查改为读取 GitHub release 列表并选择 semver 最大的版本，因此可以看到后续测试版；稳定版仍只查 `/releases/latest`。
- 预发布版本号按 SemVer 分段比较，`test.2 < test.10`，避免字符串排序导致旧测试版被当成最新。
- 稳定版发布后，测试版也会正常更新到更高的正式版。

## 0.5.6-test.2

> 测试版（GitHub prerelease），在 test.1 基础上验证 SF6 贴图扩展修复；不会成为 `/releases/latest`。

- **SF6 贴图扩展修复**：部署时把旧 `.tex.143230113` 自动改写为当前 `.tex.241101895`（Fluffy v3.057 行为）；同一 mod 同时带新旧扩展时优先使用新扩展。本地 PAK 索引确认 `.tex.241101895` 存在、`.tex.143230113` 不存在。
- 部署计划会提示“SF6 旧贴图扩展已改写”。

## 0.5.6-test.1

> 测试版（GitHub prerelease），用于验证 Silksong / BepInEx 适配与更新重启；不会成为 `/releases/latest`。

- 新增 Hollow Knight: Silksong 适配：Steam AppID `1030300`、Nexus 域名 `hollowknightsilksong`，`plugins` 部署模式把根目录 DLL、`plugins/` 和已有 `BepInEx/` 路径统一映射到 `BepInEx/plugins`，跳过说明/截图。
- 新增 BepInEx 5 运行环境：从 GitHub 最新 5.x 安装加载器到游戏根目录，识别手动安装版本，支持更新与清理；更新/清理保留 `BepInEx/plugins`、`config`、`patchers`。
- 设置页新增独立「BepInEx 运行环境」区块；mod 库缺少 BepInEx 时显示安装提示；README/About 定位改为 RE Engine + Unity/BepInEx。
- 「打开资源网页」在没有 Nexus 来源时按来源压缩包/目录的原始名搜索，不再使用用户重命名后的备注名。
- 自更新点「重启生效」现在会自动完成重启：旧实例先退出，新进程清理 `*.old` 后继续启动新版本；保留 `--root` / `--games-root`，关闭到托盘开启时也能真正退出。
- 合集选择弹窗改为固定高度，预览图区域固定为 256px 高并使用 `object-contain` 适配；切换不同尺寸的图片不再改变窗口大小。

## 0.5.5

- 设置页「前置组件」新增「清理」：删除 `dinput8.dll`、`re2_fw_config.txt`、`reframework/`、REF 日志、`reframework_revision.txt`、`openvr_api.dll` / `openxr_loader.dll`，以及 `data/prerequisites/<game>/` 下载包、state、备份和锁；mod、存档和游戏本体不动。
- 只有残余文件（没有 `dinput8.dll`）也显示清理；手动/未知安装需二次确认；游戏运行中禁用清理。
- 清理走后台任务并显示进度，完成后刷新前置状态。

## 0.5.4

- 游戏运行中禁止写游戏目录：mod 启用/禁用、部署、卸载、恢复以及 REFramework / FirstNatives 安装都会被拒绝，并提示先关闭游戏。
- mod 库顶部显示「游戏正在运行」提示，开关、卸载和合集选择按钮置灰；设置页前置组件同步显示运行状态。
- 检测方式为扫描进程的可执行文件路径，落在游戏目录下即视为运行；宿主每 3 秒后台刷新，UI 轮询只读缓存，不卡界面。
- CLI `enable/disable` 与 `deploy/purge` 同样受限制，退出码 3。

## 0.5.3

- 应用自更新显示完整进度：检查版本 → 下载（真实字节百分比）→ SHA256 校验 → 解包 → 替换文件；更新按钮同时显示安装包大小。
- 更新任务状态提升到模块级：切到其它页面再回设置页仍显示同一进度，任务结束前不会重复触发第二次替换。
- REFramework / FirstNatives 安装在设置页显示进度条与已下载/总大小；下载中禁用重复安装按钮。
- 修复并发安装或上次下载中断导致的 `The process cannot access the file ... because it is being used by another process`：
  - `data/prerequisites/<game>/install.lock` 跨进程互斥，双击或双窗口同时安装会提示“正在下载或安装”；
  - 先写唯一 `.part` 临时文件再原子替换，半包不会再被当成完整缓存；
  - 启动安装前探测缓存，损坏/半包自动删除重下，被其它进程占用时给出明确提示。

## 0.5.2

- SF6 改用 REFramework nightly 单体 `REFramework.zip`：stable 1.5.9.1 停在 2025-03，SF6 2026-05 的 Ingrid 更新后 stable 会注入失败，必须用 nightly。其它游戏仍用 stable 分游戏资产。
- 安装 REFramework 后自动开启 `re2_fw_config.txt` 的 `LooseFileLoader_Enabled=true`；`natives` 类 mod 必须开启并重启游戏才生效。
- mod 库新增「松散文件加载未开启」提示与一键开启；设置页前置组件显示松散加载状态。
- SF6 检测到旧 stable 或手动安装（无版本记录）时，提示「版本不适用于当前游戏」并可直接更新到 nightly。
- REFramework 安装状态改为只认 `dinput8.dll`，避免只有 `reframework/` 目录时误判已安装；mod 库提示条显示程序实际检查的游戏路径。
- 新增 `prereq.enableLoose` RPC。

## 0.5.1

- 启动与首页优化：`app.info / games.list / games.presets / ui.settings` 并行请求，首页不再重复请求 `games.list`；游戏图标与下载状态移到首屏之后加载，启动页只等必要数据。
- 自检日志新增启动阶段与前端 RPC 耗时，便于定位冷启动瓶颈。
- README 默认推荐框架依赖版（约 2–3 MB），自包含版保留为免运行时备选。
- `Mods` 目录里直接放入的压缩包会自动识别：有 `modinfo.ini` 按 Fluffy 合集/变体导入，没有的按普通包导入；启动时后台识别，进入 mod 库和手动刷新时补齐；未启用且来源已消失的条目自动清理，仍启用的保留并等待 `missing-source`。
- 卸载（purge）成功后清空该游戏的启用集合，mod 库开关同步变为关闭。
- REFramework 缺失提示改为按可获取的 stable 资产判断；SF6 等 `requiresReframework=false` 但支持 REFramework 的游戏也会提示并能直接安装。

## 0.5.0

- 新增 REFramework / FirstNatives 前置组件：按游戏从 REFramework stable Release 下载对应资产，缓存到 `data/prerequisites/<game>/`，只安装 `dinput8.dll`；FirstNatives 可选安装到 `reframework/plugins`，支持手动检查更新。
- 最左栏游戏图标支持拖拽排序，顺序保存在 `data/config/ui.json` 的 `railOrder`；新游戏追加、移除后清理。
- README 重写：新增图标、下载入口、GUI/CLI 快速开始、`data/backup` 说明、前置组件与开发文档入口；新增 GitHub About 文案。

## 0.4.0

- UI 优化：最小窗口 1100×700，游戏侧栏 192px，正文/表格字号下限 12px、徽标 11px；新增 warning 语义色。
- mod 库删除「目录」列，行尾新增「…」菜单；加载改为骨架行；卸载/删除改用应用内确认弹窗。
- 合集选择器自适应最大 760px、最高 80vh，新增选项筛选框；支持 Esc/Enter/Space，悬停预览保持不变。
- 新增程序图标：红黑渐变底 + 深色圆顶小怪兽与两只眼睛；exe/任务栏/托盘/文件关联/Web favicon/左栏首页按钮统一使用，16/24px 单独简化。
- 启动页重做：深色光晕背景、小怪兽弹跳/眨眼/眼睛跟随鼠标、`RR MOD MANAGER` 矢量字标、圆角滑片进度、真实启动步骤；等前端就绪后淡出，失败时页内显示重试/退出。
- 新增「导入 Fluffy 目录」：选择 Fluffy 游戏目录或 `Mods` 后，逐个导入直接子项；压缩包/文件夹各自成来源，无 `modinfo.ini` 的按普通包处理，坏包与空目录跳过汇总。把 Fluffy 游戏目录直接拖进窗口也会先探测再导入。
- 新增 UI 主题：跟随系统 / 浅色 / 深色三档；浅色使用 zinc 白内容 + 灰侧栏，深色保持原样。主题存 `data/config/ui.json`，启动首帧前注入，系统主题变化实时跟随；左栏新增太阳/月亮快捷切换，右键恢复跟随系统。启动页也跟随明暗。
- 程序图标改用新的 `icon-512.png` 源文件重新生成 ICO/favicon/左栏图标；启动页小怪兽底部改为渐隐，浅色主题不再出现突兀的黑块。

## 0.3.0

- 数据目录重构：`Games` 默认与 `RRModManager.exe` 同级，mod 与压缩包直接放在 `Games/<game>/Mods`；不再使用全局 `library`、`Downloads` 或每个 mod 的 `meta.json`，元数据集中到 `Games/<game>/mods.json`。旧数据启动时自动迁移。
- 压缩包统一懒加载：导入只记录元数据、文件清单和哈希，部署时直接从 `Mods` 里的压缩包写入游戏目录；目录来源仍保留 `<modId>/files/`。
- `mods.json` 增加上一版 `.bak`，主索引损坏时自动回退并修复；状态页/CLI 会报告索引问题。
- 状态页和 `rrm status` 报告未被索引引用的压缩包/预览图，只报告不自动删除。
- Fluffy 合集版本优先取包名（如 `... 1.1 ...`），合集大小按实际压缩包去重；同合集基础文件与选项按启用先后覆盖，不再误报冲突。
- 手动导入的 Fluffy/Nexus 风格包名会自动识别站点 id（如 `... 3093 ...`），补全 Nexus 来源并支持检查更新/打开资源页；检查更新按来源去重。
- mod 库移除「顺序」列、上移/下移与 `mods.move` 接口；列表按名称排序，启用先后仍自动决定写入顺序。
- mod 库工具栏：「导入目录」改为「游戏目录」；新增「启动游戏」，通过 `steam://rungameid/<AppID>` 交给 Steam；按钮组右对齐。
- 缺少 REFramework 时，mod 库顶部提示它是必要前置并提供官方下载地址。
- 概览页与状态页的 mod 计数与 mod 库列表一致：同一合集只算一行。
- 修复 Fluffy 根 modinfo + 单内容目录的根路径、空目录清理、预览图忽略、失效 selection 清理等。

## 0.2.3

- 修复无边框窗口在前台点任务栏按钮无法收起：补上 `WS_MINIMIZEBOX` / `WS_SYSMENU`；托盘图标单击只恢复，不再做显示/隐藏切换。
- 版本列改为 modinfo.ini 版本 → Nexus 文件版本回退；新增「检查更新」，查 Nexus 最新版本并在有更新时显示 `旧 → 新`。
- 新增 `import-fluffy`：按 `modinfo.ini` 把 Fluffy 目录/合集拆成多个 mod 导入；同一来源的多个变体共享 `bundleId`，mod 库**折叠成一行合集**，启用时才弹窗勾选要启用哪些，悬停显示预览图与说明；停用合集一次停用全部变体。CLI 支持 `--list` / `--select` / `--all` / `--enable`。
- mod 冲突不再自动覆盖：同一目标文件被两个启用的 mod 写入时整单阻塞，计划里标 `conflict`。
- mod 库右键新增「删除 mod」；仍被任何游戏启用时拒绝删除。
- 合集行右键新增「打开资源网页」：有 Nexus 来源开原页，没有则按合集名在 Nexus 搜索。
- 修复 `modinfo.ini` 在压缩包根、文件都在单个子目录时整包被判 out-of-scope：会剥掉子目录并从根读取 modinfo；预览图不再阻塞部署。
- 修复删除 mod 后 selection 留下 `missing-mod`：计划前自动清掉 staging 里不存在的 id。
- 非 `basic` 模式忽略图片文件（`1.jpg` 等），旧 staging 里的图片也不会再阻塞部署。
- 合集启用窗口按 `AddonFor` / `Dummymod` 组织成树形二级列表：一级直接勾选，`2!`/`3!`/`4!` 用 `+` 展开、组内单选（C3 测试包有两个 `4!` 组）；`Dummymod` 只做分组节点、不导入文件；支持「全部展开/收起」「全部停用」。列表改为紧凑树形行，悬停右侧看预览与说明。
- 卸载/停用后自动清理因此变空的目录；manifest 清空时清理受管路径下遗留空目录，启动时也会清理一次。
- 后台任务与下载进度条改为 shadcn-vue Progress 风格（圆角轨道 + 圆角指示条）。
- mod 库移除「计划」入口，开关/选项变更直接应用。
- Fluffy 压缩包改为懒加载：导入只记录元数据/文件清单/哈希，启用部署时直接从压缩包写到游戏目录，不再解压到 staging（目录来源仍复制）。来源包丢失时计划会报 `missing-source`。
- 数据目录改为按游戏分区：`Games/<game>/Mods` 直接放压缩包，`Games/<game>/mods.json` 存共享元数据；不再有 `Downloads` 文件夹和每个 mod 的 `meta.json` 空壳。旧数据启动时自动迁移。
- `Games` 默认放在 `RRModManager.exe` 同级，`data` 仍保存内部状态；用 `--root` 时 `Games` 跟随该根目录。旧 `<data>/Games` 会自动迁移。
- 合集大小按实际压缩包去重统计，不再把所有变体共享的文件重复相加；版本从来源包名解析（如 `... 1.1 ...`），合集行直接显示。
- Fluffy/Nexus 风格包名里的站点 id（如 `... 3093 1.1 ...`）会自动补成 Nexus 来源，手动导入的包也能「检查更新」和打开资源页；检查更新按来源去重，不会为同包的几十个变体重复请求。
- mod 库工具栏的「导入目录」改为「游戏目录」，点击直接打开当前游戏的安装目录。
- 概览页的 mod 计数与 mod 库列表一致：同一合集只算一行，不再按变体数量统计。
- 移除 mod 库的「顺序」列、上移/下移按钮和 `mods.move` 接口；启用先后仍自动决定写入顺序，但不再提供手动排序。
- mod 库在缺少 REFramework 时显示提示条，说明它是必要前置并提供官方下载地址；检测 `dinput8.dll` 与 `reframework/`。
- mod 库工具栏新增「启动游戏」，通过 `steam://rungameid/<AppID>` 交给 Steam 启动；未识别 AppID 时提示先在游戏页识别 Steam。
- 同一 Fluffy 合集内的基础文件与选项写同一路径时，按选择顺序由选项覆盖基础，不再误报跨 mod 冲突；不同合集之间的同路径写入仍阻塞。
- 支持把压缩包/目录拖入窗口导入当前游戏的 mod 库；改为拦截 WebView2 的 file:// 打开/下载获取真实路径，修复 zip 拖入不生效。
- 没有 `modinfo.ini` 的多个顶层文件夹（如 `Red/`、`Blue/`）按文件夹名拆成变体合集；`natives/reframework/Polaris` 等游戏根目录不参与分组。
- 导入前的扫描移到后台任务，大压缩包不再卡住界面。
- 版本检查改用 Nexus 文件版本（不再用 mod 详情的 version 字段），避免官网 1.1 但检测成 1.0。
- 移除界面里的命令行提示（空列表、未完成事务等），只给界面内可执行的操作说明。
- SF6 这类根目录 `*.pak` 的游戏：部署时按加载顺序改名为 `re_chunk_000.pak.patch_NNN.pak`，manifest 记录源路径以便重复部署复用编号，卸载删除。
- 游戏目录不再显示在侧栏；启动时检查目录是否存在，缺失则弹窗重选，游戏页也有「重新选择目录」。
- 设置入口移到最左侧栏底部（齿轮），下载图标在其上方；侧栏不再保留设置项。
- mod 库改为**开关即应用**：每个 mod 一个启用开关，打开/关闭（以及调整顺序）立即写入游戏，不再需要点"部署"单独执行。
- mod 库支持**双击标题重命名显示名**（只改 `meta.json`）；灰色一行显示来源资源名（Nexus 标题/压缩包名）。
- mod 库右键 mod 行弹出自定义菜单（打开资源网页 / 重命名 / 打开文件夹）；宿主关闭 WebView2 默认右键菜单，空白处右键不再出现浏览器选项。
- 大小列改由服务端 `totalBytes` 汇总，避免前端累加导致的显示错误。
- 下载中心：暂停（保留 `.part`、可续传）/ 继续 / 取消（中止并清理），全部用图标；支持断点续传（`Range` + `.part`，服务器不支持时自动重下）。
- 启动时显示带跑马灯的启动页，避免 WebView2 初始化期间白屏。
- 托盘图标左键单击只恢复窗口；任务栏按钮保持系统默认的收起/叫回切换。
- 预设内置 Steam AppID（SF6/铁拳8/RE2/RE3/RE4/RE8），启动时自动抓**商店方形图标**（`common.icon` 优先，`clienticon` 兜底），不再用横版头图；缓存为 `cache/steam/<appid>-icon.*`。
- 下载包归档到 `<数据根>/downloads/<gameKey>/`；mod 库每行、游戏卡片都能一键打开本地文件夹。
- 导入时如果文件都不在受管路径内，不再直接失败：保留全部文件并在部署计划里标出越界项。
- 下载中心：nxm 链接改为进入队列，按顺序逐个下载；左栏下载时只显示一个旋转图标（多于 1 条带数量角标），点击打开下载中心，可查看队列状态并清除已结束任务。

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
