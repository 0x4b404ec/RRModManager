# 桌面界面

薄宿主 + WebView2 + Vue。宿主不写业务，界面不碰 manifest。

## 结构

```
src/RRModManager.App/        WinForms 无边框窗口 + WebView2 + 消息转发（无业务）
  WindowChrome.cs            DWM 圆角/深色、四边缩放命中、拖动标题栏
  JobRunner.cs               写操作丢线程池执行，进度/结果用 JSON-RPC 通知推回页面
web/                         Vue 3 + Vite + TS + Tailwind 4 + shadcn-vue 约定
  components/Rail.vue        最左 72px 游戏栏
  components/Sidebar.vue     随上下文切换的二级导航
  components/WindowControls.vue  右上角浮动窗口按钮
  jobs.ts                    runJob：发起后台任务并消费进度/结果通知
  rpc.ts                     RpcClient：WebView2 实现 + 浏览器 Mock（含假进度）
Core/Protocol/               JSON-RPC 分发器与服务注册（可单测）
```

## 窗口

- 没有标题栏：顶部约 64px 空白带（拖动 + 浮动按钮），内容面板从带下方开始，四周留 8px 空隙。
- 窗口按钮（最小化/最大化/关闭）在空白带里，不进入内容面板。
- 拖动由 `window.drag` 走 `WM_NCLBUTTONDOWN`；四边缩放由 `WS_THICKFRAME` + `WM_NCHITTEST` 负责。

## 导航

- 左栏：Home + 已注册游戏（图标取自游戏目录里最大的 exe，取不到则退回首字母色块）+ 预置未注册游戏（虚线 + `+`）；底部显示下载进度与当前版本号。
- 二级栏：仅 Home 上下文显示「概览 / 游戏 / 下载中心」；点击左侧游戏图标直接进入该游戏的 mod 库（游戏页不显示二级栏与部署状态入口，内容区占满宽度）；设置固定在最左栏底部。
- 概览页：品牌欢迎区 + 四项简短统计卡片（游戏 / Mod / 已启用 / 库体积；只显示大号数值与短标题，说明文字放卡片 hover 悬浮提示）+ 游戏卡片网格；每张游戏卡片使用统一圆角徽章：类型按颜色区分（PAK=主题红橙、松散文件=蓝青、BepInEx=紫、基础=灰），状态（就绪=绿、警告=黄、缺失=红），以及有已启用 mod 时的绿色「已启用 N 个 Mod」徽章；空状态可直接去设置添加游戏。
- 深链接：`#/home/overview`、`#/home/games`、`#/home/settings`、`#/game/<key>/mods`、`#/game/<key>/status`（status 仅保留深链接兼容，不再有界面入口）；宿主 `--route /game/re4/mods` 可直接打开。

## 通道

- 请求：`window.chrome.webview.postMessage({jsonrpc, id, method, params})`。
- 响应：宿主 `PostWebMessageAsJson(reply)`。
- 通知：同一通道免 id 消息，`method` 为 `job.progress` / `job.done`。
- 静态资源走 `SetVirtualHostNameToFolderMapping("app.local", "wwwroot")`，无本地端口。

### 方法

| 方法 | 说明 |
|---|---|
| `app.info` / `games.list` / `mods.list` `{gameKey}` / `status.get` / `plan.get` | 只读；`mods.list` 只返回汇总字段（`fileCount`、SF6 `characters` 等），不下发完整 `files` 清单 |
| `mods.import` `{gameKey, path}` | 导入（path 来自宿主的文件对话框） |
| `mods.recognize` `{gameKey}` | 识别 `Mods` 下新放入的压缩包，清理未启用且来源丢失的条目 |
| `fluffy.scan` `{path}` | 扫描 Fluffy 目录/压缩包里的 `modinfo.ini`，返回候选 mod |
| `fluffy.import` `{gameKey, path, keys}` | 只导入选中的候选（keys 为相对路径） |
| `fluffy.importLibrary` `{gameKey, path}` | 扫描并导入 Fluffy 游戏目录/Mods 下的每个压缩包与文件夹 |
| `fluffy.scanLibrary` `{path}` | 只读探测是否为 Fluffy 游戏目录/Mods（拖拽前识别） |
| `prereq.list` / `prereq.check` | 读取各游戏前置状态 / 手动检查最新版 |
| `prereq.installReframework` `{gameKey}` | 下载并安装当前游戏的 REFramework；所有游戏使用 `praydog/REFramework` stable 的分游戏资产（SF6 使用专用 `SF6.zip`） |
| `prereq.enableLoose` `{gameKey}` | 已装 REFramework 时，把 `re2_fw_config.txt` 的 `LooseFileLoader_Enabled` 设为 true |
| `prereq.cleanup` `{gameKey}` | 删除该游戏的 REFramework/FirstNatives、配置、运行时目录、日志/VR DLL 与下载缓存；不动 mod |
| `bepinex.list` / `bepinex.check` | 读取 BepInEx 状态 / 检查 GitHub 最新 5.x |
| `bepinex.install` `{gameKey}` | 下载并安装 BepInEx 5 到游戏根目录，保留 plugins/config |
| `bepinex.cleanup` `{gameKey}` | 只删除 BepInEx 加载器，保留 plugins/config/patchers |
| `prereq.installFirstNatives` `{gameKey}` | 下载并安装可选 FirstNatives 插件 |
| `games.setDirectory` `{gameKey, directory}` | 目录被移动/换盘后更新游戏路径 |
| `games.remove` `{gameKey}` | 注销游戏并清空该游戏的选择/manifest/journal/tx；保留 mod 库、预览和译文 |
| `backup.status` | 读取 `data/backup` 的总占用、文件数与可清理量 |
| `backup.cleanup` | 删除不再被 manifest/journal 引用的备份和半包 `.tmp` |
| `game.running` `{gameKey}` | 只读查询游戏进程是否运行（宿主后台刷新快照，页面轮询） |
| `mods.enable` `{gameKey, modId, enabled}` | 开关启用/禁用（界面随后自动 `deploy.run`）；游戏运行中拒绝 |
| `mods.enableMany` `{gameKey, enable?, disable?}` | 批量开关启用/禁用（合集选项一次变更，只做一次运行检查与一次 selection 写入）；游戏运行中拒绝 |
| `mods.rename` `{gameKey, modId, name}` | 改 mod 显示名（只改 meta） |
| `mods.delete` `{gameKey, modId}` | 从该游戏 mod 库删除（仍启用时拒绝） |
| `mods.preview` `{gameKey, modId}` | 取 mod 预览图 URL（本地虚拟主机 `rrm-preview.local` 映射 `data/cache/previews`，不再下发 base64 data URL） |
| `deploy.run` / `purge.run` `{gameKey}` | 安装/部署 / 卸载全部（`purge.run` 同时卸载 RRM 管理的服装槽位，并返回 `slotsRemoved` / `slotsPreserved` / `slotWarnings`） |
| `slots.status` `{gameKey}` | 只读返回 SF6 `{ loader, slots }`（loader 状态 + RRM 槽位与 `outfits.json` 只读匹配状态） |
| `slots.inspect` `{gameKey, sourceKind, sourceId, sourceModIds}` | 只读检查选中 mod/合集选项：默认槽位名、角色候选与警告 |
| `slots.install` `{gameKey, sourceKind, sourceId, sourceModIds, character, outfitName, replaceExisting?}` | 后台任务：合成并写入 `costume_mods/<Character>/<OutfitName>/`；同名 RRM 槽位需 `replaceExisting` |
| `slots.uninstall` `{gameKey, slotId}` | 只删除文件与记录一致且无额外文件的 RRM 槽位目录 |
| `slots.loader.install` `{gameKey, packagePath?, allowOverwrite?}` | 后台任务：安装/更新官方 Slots Loader；有冲突先返回 `needsConfirmation/conflicts`，确认后备份并覆盖 |
| `slots.loader.uninstall` `{gameKey}` | 卸载 RRM 管理的 loader 文件，保留外部修改文件、槽位与配置 |
| `mods.conflicts` `{gameKey}` | 只读返回全库按目标路径重叠的跨合集冲突组 `{path, modIds}`（同合集内部不算冲突）；前端在 mod 成员与文件摘要未变时复用上次结果 |
| `jobs.run` `{method, params}` | 把白名单里的写方法丢到后台执行，返回 `{jobId}` |
| `file.pickArchive` / `file.pickFolder` | 宿主弹系统对话框（WebView2 拿不到本地路径） |
| `window.*` | 窗口控制 |

写操作在后台线程执行，进度通过 `job.progress`（operation/stage/current/total/message）推送，完成后 `job.done` 带 `result` 或 `error`。宿主对 `job.progress` 按约 150ms 节流（阶段切换与结束补发最后一条），避免大部署几千条通知淹没界面；前端 `runJob()` 负责把两者接到 Promise 与进度条，JSON-RPC 响应直接流式写出。

## 预置游戏

- `config/ui.json` 的 `pinnedPresets`（默认 `["sf6"]`）决定左栏预置哪些**未添加**的游戏。
- 设置页「支持的游戏」列出全部预设：`已添加` 的显示目录键，未添加的可以「选择目录」直接按预设注册。
- 「显示在左栏」对未添加的预置走 `games.setPinned`，对已添加的游戏走 `games.setRailVisible`：后者只把游戏键写进 `hiddenRailGames` 隐藏左栏图标，游戏注册、mod 库和部署都不受影响，重新勾选即可恢复。
- 两个开关都立即写回 `ui.json` 并刷新左栏。

## 开发

```powershell
cd web
npm install
npm run dev          # 浏览器 + MockRpc，可看假进度
npm run build        # 产出 dist/，dotnet build 自动拷到 wwwroot
```

```powershell
dotnet build src/RRModManager.App
```

`node_modules` 不存在时只警告，不阻塞后端开发；CI 先 `npm ci`。

## 数据与便携

- 数据根同 CLI：默认 `<程序目录>/data`，`--root` / `RRM_ROOT` 可覆盖。
- WebView2 用户数据放在 `<数据根>/webview2`，不写 `%LOCALAPPDATA%`。
- 宿主启动即持有写锁；此时 CLI 写命令返回退出码 3，只读命令正常。

## 自检（无人工点击）

```powershell
# 首屏：桥接通、窗口按钮存在
RRModManager.exe --self-test --root <目录>

# 下载中心：左栏下载图标与角标
RRModManager.exe --self-test-download --root <目录>

# 后台任务：真实发起 deploy.run，校验进度通知与 job.done
RRModManager.exe --self-test-job --root <目录> --route /game/re4/mods

# 自更新：把 RRM_UPDATE_API 指向 mock 后，执行 update.apply（下载→校验→整目录替换）
RRModManager.exe --self-test-update --root <目录>
```

结果写入 `<数据根>/ui-self-test.log`，退出码 0/1。`--self-test-job` / `--self-test-update` 会真实改文件，请用测试数据根。

## 更新

- 设置页「更新」：`update.check` 查最新版并返回当前安装包大小；`update.apply` 走后台任务（检查版本 → 下载 → SHA256 校验 → 解包 → 逐文件替换）。
- 下载阶段显示真实字节进度（`1.2 / 2.3 MB · 52%`）及当前来源/包名（直连 GitHub 超时切镜像时显示镜像域名），校验/解包/替换显示阶段与文件计数；更新任务状态放在模块级，切到别的页面再回来仍显示同一进度，任务结束前不会重复触发第二次替换。
- UI 包是整目录替换：旧文件改名为 `*.old` → 放新文件；失败则整体回滚。`data/` 永远跳过。
- 替换完成后页面显示「重启生效」；`window.restart` 起新进程并带上 `--post-update-cleanup <安装目录> --wait-pid <旧进程> --root <数据根> --games-root <Games>`，旧窗口先退出，新进程等旧实例释放锁、删掉 `*.old` 后继续正常启动新版本。关闭到托盘开启时也会真正退出。
- 本地构建（`Distribution=ui-dev`）不能自更新，只会提示手动下载。

## 设置页

- 入口固定在**最左侧栏底部**（齿轮图标，下载图标在其上方，下面是版本号）。
- 关闭按钮：最小化到托盘 / 直接退出（写 `ui.json` 的 `closeToTray`，单击托盘图标恢复）。
- **SF6 Slots Loader**（仅在「游戏组件」中选中 SF6 时显示）：显示已安装版本、固定版本 `1.42.0.1`、是否可更新、被修改/缺失文件数、是否需要 REFramework、游戏是否运行中；支持安装/更新/重装、卸载（保留槽位与配置）、从本地官方 zip 安装。缺 REFramework 时确认后先安装 REFramework 再安装 loader；目标已有非 RRM 管理或已漂移文件时先列出冲突，确认后备份到 `data/slots/loader/backups` 再覆盖；下载失败按自更新同样的镜像顺序回退。
- **游戏组件**：单栏内的统一组件区域（不再为前置组件 / BepInEx / SF6 Slots Loader 分成多张卡片）；顶部为已注册游戏下拉选择器（默认第一个，游戏被移除后自动回退），下方按所选游戏分区平铺显示可用组件：REFramework / FirstNatives、BepInEx（仅需要时）、SF6 Slots Loader（仅 SF6）；「检查更新」只检查当前选中游戏；各分区进度/提示/错误显示在对应组件内，切换游戏时清空旧提示；无已注册游戏时显示空态。没有左右分栏。
- 支持的游戏：默认收起，展开后可「选择目录」注册、或用「启用」开关控制是否在左栏显示入口（已添加的游戏隐藏图标不影响注册和 mod；未添加时控制预置入口）；顶部显示已启用数量。
- Nexus 账号：粘贴 API key 保存并校验（本地 DPAPI 加密，只存本机），也可清除。
- Nexus 链接：nxm:// 开关与当前注册命令。
- 关于：应用信息、检查更新/更新/重启、文档与仓库链接、第三方组件。

## mod 库

- 页面标题为 `MOD库`；主体为常驻三栏「列表 | 选项 | 详细信息」，宽度三等分。CSS 视口 ≥1024px 时三栏并排、各栏内部纵向滚动；<1024px 时按「列表 → 选项 → 详细信息」纵向堆叠并由内容区整体滚动。全程不出现横向滚动，单行文本用 `…` 省略，详情描述最多 8 行省略。
- mod 列表默认不选中任何行；单击行只选中、不启停。每行三层信息：① 名称 + 实心主色「合集」徽章 + 安装方式徽章（普通启用显示绿色「替换安装」；存在 RRM 管理的槽位显示蓝色「槽位安装」，即使待重启/不在上次结果/文件被修改也算；两者都有同时显示；都没有显示「未启用」）；② 角色标签 + 插槽 + 格式 + 大小；③ 版本（缺失显示「版本未知」）+ 最后导入时间（`YYYY-MM-DD HH:mm`）+ 有冲突时的红色「冲突」徽章；行尾保留「更多操作」菜单，无行悬停预览浮窗，无横向滚动。普通启用或槽位安装任一存在，行左侧显示 4px 主题色竖条与轻微染色，顶部「已启用」计数也按此统计。
- **冲突可视化**：选中 mod/合集后，详情栏显示「冲突资源」区块，高亮冲突目标路径，并列出与当前库中其他 mod/合集的重叠及对方启用状态（已启用优先排序）；同一合集内部选项覆盖不算冲突；每行有冲突时显示红色「冲突」徽章。全库冲突由只读 `mods.conflicts` 按部署目标映射计算。
- **空详情引导**：未选中任何 mod 时，详情区显示预览图占位引导面板，列出「预览、选项、角色/插槽、版本、导入时间、冲突、安装/卸载」等可查看内容。
- 副标题固定为 `角色名 - 插槽 - 压缩包格式 - 大小`：SF6 角色优先用宿主按所选文件路径 `esfNNN` 计算并随 `mods.list` 返回的 `characters`（与 Slotsloader/`SlotsCharacterMap` 一致，同一 mod 多角色显示 `多角色`），文件里没有可识别角色时才回退 `modinfo.ini` 的 `category` 按 `>` 拆分后的最后一段（如 `!Characters > Mai` → `Mai`）；非 SF6 游戏只使用 `category` 规则；插槽从 modinfo 的 `name`/`variantName`/`AddonFor` 或来源/压缩包文件名匹配 `C+数字`（如 `C2`），或匹配按词边界的 `outfit` + 可选空格/`_`/`-` + 数字（忽略大小写、去前导零，如 `outfit01`、`Outfit 02` → `C1`/`C2`），同段文本中 `C+数字` 优先；压缩包格式取来源扩展名大写、目录为「文件夹」，大小按压缩包去重统计；缺失显示 `未知角色` / `未知插槽`，合集汇总多值显示 `多角色` / `多插槽`，多个格式显示 `多格式`。
- 筛选区：搜索框旁提供单选角色下拉（「全部角色 (N)」+ 当前 mod 库实际出现的角色，按名称排序并显示数量；存在未知角色 mod 时追加「未知角色」选项）；角色筛选与关键词搜索按 AND 组合，合集只要任一成员匹配所选角色即显示；选项随导入/删除/刷新动态更新，刷新保留筛选，选中角色不存在时自动回到全部角色；切换游戏时重置。
- 选中单个 mod 时中间栏按合集选项行同样式只显示一条选项，文本取 `modinfo.ini` 的 `name`（缺失回退当前显示名），默认选中；安装仍安装整个 mod；右侧详情显示预览、标题、描述与翻译；选中合集时中间栏显示树形选项列表（按 `AddonFor` / `Dummymod` 组织，二级选项组内单选且再次点击已选项可取消，支持筛选、`翻译全部备注`、`全部展开/收起`），右侧详情跟随悬停选项显示预览、说明与翻译；没有可选项时显示「暂无可预览的选项」占位。未选中时两栏分别显示占位提示。
- 右侧详情栏底部为操作区，安装/卸载互斥只显示一个：单 mod 未启用显示 `安装`、已启用显示 `卸载`；合集未安装或当前勾选与已启用集合不一致时显示 `安装`（可直接应用新勾选），已安装且勾选一致（或已安装但清空勾选）时显示 `卸载`。`安装` 对单 mod 启用并部署整包（保留其他已启用 mod），对合集应用当前勾选集合；`卸载` 对单 mod 仅卸载当前 mod，对合集卸载该合集全部已安装变体；合集显示当前已选数量。顶部工具栏保留「卸载全部」，用于卸载当前游戏全部受管文件；SF6 还会批量卸载 RRM 管理的服装槽位。
- 列表行启用标识：已启用行（合集任一成员已启用）左侧显示 4px 圆角主题色竖条（`--primary`）并叠加轻微主题色背景；未启用行无竖条且标题/副标题降低对比度；选中高亮与悬停效果保留。
- **SF6 额外服装槽位**（独立于普通安装/启用状态）：
  - 工具栏「服装槽位」打开管理弹窗，列出所有 RRM 管理的槽位（角色、槽位名、来源 mod/合集与选项、状态、卸载）；详情区显示当前选中来源的已安装槽位数量与快捷卸载。
  - 详情栏底部在普通「安装/卸载」之外提供「安装为服装槽位」；复用中栏选项树当前勾选，按主文件先铺、选项树顺序后覆盖（Fluffy 语义）合成 `reframework/costume_mods/<Character>/<OutfitName>/`（`modinfo.ini` + `natives/...`），写入前运行 SF6 修复管线；仅处理 `natives/`，按文件路径 `esfNNN` 识别角色，多角色时在弹窗选择单一分支，纯 `.pak`/无可用 natives 阻止安装。
  - 槽位名称默认取 `modinfo` name 或合集名，可编辑；同一来源可创建多个不同名称/选项的槽位；同名 RRM 槽位确认后原地更新，非 RRM 同名目录拒绝覆盖。
  - 缺少 SF6 Slots Loader 时提示一键安装（必要时先安装 REFramework，冲突按 loader 规则确认）；游戏运行中或后台任务中禁止安装/卸载。
  - 安装/卸载后提示重启游戏生效；只读解析 `reframework/data/SF6_Costumes_Data/outfits.json` 显示「已加载 / 待重启生效 / 不在上次 loader 结果中 / 文件已修改/缺失」，绝不改写 loader 数据文件；卸载只删除全部文件与记录一致且无额外文件的 RRM 槽位目录，外部修改时拒绝并保留。
  - 「卸载全部」和 CLI `rrm purge` 会同时批量卸载 RRM 管理的服装槽位（即使没有普通部署 manifest 也可清理槽位）；安全可删的槽位删除并移除记录，文件被外部修改/含额外文件/路径异常或删除失败的槽位跳过保留并在结果与界面中提示；不卸载 Slots Loader 本体、REFramework 或其它非 RRM 槽位。
- 白色标题是显示名，**双击可重命名**（写 `mods.rename`，只改 `mods.json`，不重新部署）。
- 表格仅名称列自适应 + 操作列固定；标题和副标题单行省略，悬停可看完整文本。窗口变窄时名称列变窄但不出现横向滚动。
- 预览图仅在右侧详情栏展示（`object-contain`）；优先级：`modinfo.ini` 的 screenshot/preview 字段 → 根目录 `screenshot/preview/thumbnail` → 根目录 `Images/` 第一张图片（大小写不敏感、自然排序、支持 jpg/jpeg/png/webp/gif）。旧 mod 缺图时查看预览会按需从来源压缩包或 `Mods/<id>/files` 补提取并缓存。前端预览按需加载（合集只加载当前悬停成员，不再预加载全部成员），只保留当前详情项的 URL；图片由宿主映射到 `rrm-preview.local` 的 `data/cache/previews` 直接加载，不再经 JSON-RPC 传 base64。
- 手动导入的 Fluffy 包会从包名里的站点 id 自动补上 Nexus 来源（如 `... 3093 1.1 ...`），仍用于资源网页与右键菜单；版本信息不再在界面显示，mod 数据里的 `version` 字段与更新检查逻辑已移除。
- 多 mod 冲突**不再自动后者覆盖**：同一目标文件被两个启用的 mod 写入时整单阻塞，计划里标 `conflict`，要求先停用其中一个。
- **Fluffy 导入**：导入压缩包/目录时先扫描 `modinfo.ini`，所有候选都会入库；同一来源的多个变体共享 `bundleId`，**在 mod 库里只显示一行合集**，选中合集后在中间栏编辑其选项（不再弹出独立选择窗口）；`Dummymod` 只作为分组节点，没有可部署文件。支持「全部展开/收起」与选项筛选。
- **多文件夹包**：压缩包/目录没有 `modinfo.ini`，但有 ≥2 个非游戏根目录的顶层文件夹（如 `Red/`、`Blue/`），按文件夹名拆成变体合集；`natives/reframework/Polaris` 等游戏根目录不参与分组。
- 如果 `modinfo.ini` 在压缩包根、实际文件都在单个子目录（如 `1) xxx files/`），会剥掉该子目录并从根读取 modinfo；`sb/1.jpg` 之类预览图不会进入部署计划。
- 扫描与导入都是后台任务（`fluffy.scan`/`fluffy.import`/`fluffy.importLibrary`/`mods.import`），大包只影响进度，不卡住界面。
- **导入 Fluffy 目录**：「导入压缩包」下拉里的第二项；选择 `Games/<游戏>` 或 `Mods` 目录后，逐个扫描直接子项。每个压缩包/文件夹独立成来源，有 `modinfo.ini` 的走合集，没有的按普通包/目录导入；坏包、空目录、非压缩文件跳过并汇总，不中止整次导入。
- **拖拽导入**：把压缩包/目录拖进窗口，宿主拦截 WebView2 的 file:// 打开/下载拿到真实路径；目录会先探测是否为 Fluffy 游戏目录，是则逐项导入，否则按普通目录导入。
- **Mods 目录自动识别**：直接往 `Games/<game>/Mods` 放压缩包即可；启动时后台扫描，进入 mod 库或点刷新时补齐。有 `modinfo.ini` 按 Fluffy 合集/变体处理，没有的按普通包；未启用且包已删除的条目会自动清理，启用中的保留并报告 `missing-source`。
- **启动页**：深色光晕 + 小怪兽（弹跳、眨眼、眼睛跟随鼠标）+ `RR MOD MANAGER` 矢量字标 + 圆角滑片进度；显示“准备运行环境 / 整理 mod 库 / 加载界面 / 读取游戏库 / 完成”，等前端 `__rrmReady` 后淡出。启动失败时在页内显示错误与「重试 / 退出」。
- **主题**：设置页顶部「外观」支持跟随系统 / 浅色 / 深色，新配置默认深色；浅色为 zinc 白内容 + 灰侧栏。主题存 `data/config/ui.json`，启动首帧前注入避免闪烁；左栏太阳/月亮按钮左键切换明暗、右键恢复跟随系统；启动页同步明暗。
- **滚动条**：全局 8px 细窄圆角滑块、透明轨道、无上下箭头；默认隐藏，鼠标悬停可滚动容器时显示；颜色取主题次要前景色半透明，悬停变亮、按下加深，自动跟随明暗主题。
- **REFramework / FirstNatives**：设置页「前置组件」按游戏显示状态与下载进度条；从 `praydog/REFramework` 最新 stable release 下载各游戏分游戏资产（SF6 使用专用 `SF6.zip`），均只安装 `dinput8.dll` 并缓存到 `data/prerequisites/<game>/`；安装后自动把 `re2_fw_config.txt` 的 `LooseFileLoader_Enabled` 设为 `true`。
- 前置安装用 `data/prerequisites/<game>/install.lock` 做跨进程互斥，双击或两个窗口同时安装会直接提示“正在下载或安装”；下载先写唯一 `.part` 文件再原子替换，上次中断留下的半包会自动删除重下。FirstNatives 可选安装到 `reframework/plugins`，手动检查更新。
- **清理 REFramework**：设置页每个游戏行有「清理」按钮，只要有任意 REF 残留就显示。确认后删除 `dinput8.dll`、`re2_fw_config.txt`、`reframework/`、REF 日志/revision、两个 VR DLL 和整个下载缓存；mod、存档和游戏本体不动。没有安装记录（手动/未知）会再弹一次确认，游戏运行中禁用。
- **BepInEx 运行环境**：在「游戏组件」中选中有 `RequiresBepInEx` 的游戏时显示对应分区。从 BepInEx GitHub 最新 5.x 安装 `winhttp.dll`、`doorstop_config.ini`、`.doorstop_version`、`BepInEx/core/`；更新只覆盖加载器，保留 `plugins/config/patchers`。清理同样只删加载器；手动安装会被识别版本。插件部署时根 DLL、`plugins/` 与已有 `BepInEx/` 路径统一映射到 `BepInEx/plugins`，跳过 `modinfo.ini`、截图和 README。
- **左栏排序**：游戏/待添加预置图标可拖拽排序，顺序保存到 `data/config/ui.json` 的 `railOrder`；Home 与底部工具固定。
- **README**：顶部图标、下载入口、GUI/CLI 快速开始、`data/backup` 说明、前置组件和开发文档入口。
- **启动游戏**：mod 库右上角「启动游戏」用 `steam://rungameid/<AppID>` 交给 Steam 启动，保留覆盖层、云存档和 DRM；未识别 AppID 时提示先到游戏页「识别 Steam」。
- **压缩包懒加载**：`import-fluffy` 遇到压缩包只读取 entry 名/modinfo/预览图并记录文件清单与哈希，不把包解压/复制到 staging；启用部署时才直接从压缩包把选中的 entry 写到游戏目标。目录来源仍按原方式复制导入。来源压缩包需保留；计划时会检查，丢失会报 `missing-source` 并提示重新导入。
- **缺少 REFramework**：游戏有可用资产但目录里没有 `dinput8.dll` / `reframework/` 时，mod 库顶部显示提示条，提供「为本游戏安装」与官方下载页。
- **松散文件加载未开启**：REFramework 已装但 `re2_fw_config.txt` 没开 `LooseFileLoader_Enabled` 时，mod 库顶部提示并提供一键开启；`natives` 类 mod 必须开启后重启游戏才生效。
- 右键 mod 行弹出自定义菜单：打开资源网页（Nexus 页面）、重命名、打开文件夹；右键其它区域不弹菜单（宿主已关闭 WebView2 默认菜单）。
- SF6 这类受管路径含 `*.pak` 的 `pakMods` 游戏：根目录 `.pak` 部署时改名为 `re_chunk_000.pak.patch_NNN.pak`（按启用顺序，已有 patch 文件会跳过其编号）；manifest 记录源路径，重复部署复用同一编号，卸载删除。
- SF6 loose 文件部署时把旧 `.tex.143230113` 目标路径改写为 `.tex.241101895`（Fluffy v3.057 行为）；同一 mod 同时带新旧扩展时优先新扩展，部署计划会显示提示。
- SF6 部署 `natives/stm/product/model/**/*_cmd*.user.2` 时，按内置 RE_RSZ 映射重算 InstanceInfo/UserdataInfo 的 CRC 哈希（Fluffy v3.081 行为）；只改 CRC 字段，不改变长度和布局，已修复的文件重复部署不会再重写。PAK 内的 CMD 不处理。
- 详情栏的标题/描述提供「翻译」：英文文本经 MyMemory 译为简体中文，可切换原文；首次点击先确认联网。文本主要是中文时不显示按钮。
- 选项栏顶部提供「翻译全部备注」：批量翻译当前合集所有非 Dummy 选项的描述，跳过中文和已缓存内容；首次批量操作单独确认，显示进度并可中途停止，单条失败会继续处理其余项。
- 译文按 `游戏 + mod + 字段` 缓存到 `data/cache/translations.json`；标题和描述都有有效缓存时，下次选中默认显示译文。源文变化会让旧缓存失效。
- 删除单个 mod 时清理该 mod 的译文，删除合集时清理全部成员；停用、卸载和 purge 不清缓存。旧版扁平缓存无法关联 mod，升级后直接丢弃重建。
- 详情栏的 mod 名最多 2 行、描述最多 8 行，超出部分以省略号截断；悬停可看完整文本。
- mod 库顶部标题/工具栏与筛选行在窄窗口或高 DPI 缩放下自动换行，按钮保持可读、不裁切、不出现横向滚动；筛选框自适应宽度。
- 计划前会自动清掉 selection 里 mod 库已不存在的 mod id（`missing-mod`），避免删过 mod 后永远卡住部署。
- 非 `basic` 模式下，图片文件（`1.jpg`/预览图）不参与部署，旧 staging 里的图片也不会再触发 `out-of-scope`。
- 「安装」按选择写入并部署；「卸载全部」按 manifest 还原并清空该游戏的部署与启用集合，同时卸载 RRM 管理的服装槽位（外部修改的槽位保留并提示）；列表筛选把选中行过滤掉时会清除选中并回到占位。
- **游戏运行中禁止写游戏目录**：按进程可执行文件路径是否落在游戏目录判断运行状态；运行中安装、卸载、卸载全部全部置灰，后端 `mods.enable` / `deploy` / `purge` / `recover` 与前置安装也会再次拒绝（CLI 退出码 3）。宿主每 3 秒后台刷新，页面每 2 秒轮询只读缓存。
- 卸载或停用最后一个 mod 后，会从被删文件所在目录向上清理空目录（停在游戏根目录）；manifest 清空时还会清理受管路径下遗留的空目录，启动时也会做一次。
- 右键 mod 行可删除 mod 库里的 mod；仍被任何游戏启用时会拒绝，先停用再删。合集行右键始终有「打开资源网页」：有 Nexus 来源开原页，没有则按来源压缩包/目录的**原始名**在 Nexus 搜索；显示名重命名后不会影响搜索词。

## 下载中心

- nxm 下载进入队列，按加入顺序逐个执行；每项显示排队/下载中/完成/失败/已取消。
- 下载中显示**数值进度**：`已下载 / 总大小` 与百分比；拿不到 `Content-Length` 时至少显示已下载字节数。
- **取消**：running/queued 都可以取消；取消会中止请求并删除未完成的 `.part`，不留半截文件。
- **断点续传**：下载写入 `<文件>.part`，下次同一 URL 会带 `Range` 续传；服务器忽略 Range（返回 200）时自动从头下。
- 左栏下载时只显示一个旋转图标（多条任务显示数量角标，知道总大小时图标下方显示百分比），点击进入「下载中心」；侧栏也常驻入口并带角标。
- 「清除已结束」移除 done/failed/cancelled 项；正在下载的任务不会被清掉。

## Steam 信息

- 游戏页每张卡片有「识别 Steam」：先从 `steam_appid.txt` 读 AppID，否则扫 Steam 的 `libraryfolders.vdf` + `appmanifest_*.acf` 按安装目录匹配；预设里已知的 AppID 直接内置，启动时会自动补抓。
- 命中后调 `api.steamcmd.net/v1/info/{appid}` 取名称与**方形图标**：优先 `common.icon`（jpg），失败退 `common.clienticon`（ico），都从 `media.steampowered.com/steamcommunity/public/images/apps/<appid>/` 取；**不用 header_image**（横图放进 72px 左栏会被压扁）。
- 图标缓存在 `<数据根>/cache/steam/<appid>-icon.{jpg,png,ico}`；文件名带 `-icon`，与旧版横图缓存区分。缓存存在时 `games.icons` 优先用它，否则回退到游戏 exe 图标。
- 数据源与 SteamSideload 相同；不抓 steamdb.info 网页（无公开 API，抓取会被 Cloudflare 拦）。
- 托盘图标单击只负责恢复窗口（不做显示/隐藏切换）；任务栏按钮保留 `WS_MINIMIZEBOX`/`WS_SYSMENU`，在前台点它收起、在后台点它叫回。

## 游戏目录

- 侧栏不再显示游戏目录路径（只作为内部配置）。
- 启动时检查每个已注册游戏的目录：不存在就用应用内弹窗逐个提示，可选择「重新选择目录」「删除游戏」或「稍后」；选「稍后」保留配置，部署时仍会以 `game-directory-missing` 阻塞。
- 游戏页的卡片在目录缺失时显示红色提示、「重新选择目录」和「删除游戏」；删除确认使用应用内确认框，不弹原生对话框。
- 设置页「存储维护」显示 `data/backup` 的总占用、文件数、可清理量与「清理未引用备份」按钮；卸载、恢复和删除游戏后自动清理一次，清理失败不影响主操作。
- 删除 mod/合集时同步清理 `data/cache/previews/<game>/` 中不再被 mod 索引引用的预览图。
- 更新重启完成后的新进程会清理 `data/updates` 下载/解包临时目录；启动阶段和失败原因写入 `data/logs/ui.log`（超过 2 MB 轮转一次）。更新重启和正常退出都带 5 秒退出看门狗，防止 WebView2 Dispose 卡住留下黑屏进程。
- `index.html` 带版本查询参数加载，更新后首次启动不会复用旧 WebView2 页面缓存；启动页最多等 20 秒页面就绪，超时会显示错误而不是直接淡出成空白。
- 「删除游戏」只注销配置并清空 `state/<game>/`（启用集合、manifest、journal 和事务目录），保留 `Games/<game>/` 的 mod 库、预览和译文缓存；重新添加同一游戏后 mod 仍在，但需要重新启用。

## Nexus 链接（nxm://）

- Nexus 的「Mod manager download」走 `nxm://<game>/mods/<modId>/files/<fileId>?key=…&expires=…`。
- 设置页「Nexus 链接」开关写入 `HKCU\Software\Classes\nxm`（不需要管理员），命令是 `"<exe>" --nxm "%1"`；用 `--register-nxm` / `--unregister-nxm` 也能直接注册/注销。
- 程序已在运行时：第二个进程只把链接通过命名管道转给现有窗口，自己退出，不会开第二个实例。
- 收到链接：解析 → 找到 `NexusDomain` 匹配的已注册游戏 → 确认框 → 用链接里的 `key`/`expires`（免费账号）或已保存的 API key 下载 → 导入并加入启用集合 → 刷新 mod 库。
- 没有 API key、没有对应域名、解析失败都会弹明确提示，不会静默失败。

## 已知限制

- 后台任务的进度条使用 shadcn-vue Progress 风格：圆角轨道 + 圆角指示条。
- 冲突处理是阻塞整单（冲突文件不会写入任何一个版本），需要手动停用一个 mod。
- 前端没有 `vue-tsc` 类型检查脚本，靠 `vite build` 兜底。
- 打包仍只有 CLI 两个资产，GUI 资产在 P4。
