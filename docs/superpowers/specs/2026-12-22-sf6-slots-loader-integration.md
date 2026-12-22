# SF6 Slots Loader 额外服装槽位集成（设计）

- 日期：2026-12-22
- 状态：已实现（2026-12-22）
- 关联：[RRM 与 Slotsloader Manager 对比](../../sf6-slotsloader-comparison.md)、[SF6 开发文档](../../sf6-development.md)

## 1. 范围

在 RRM 中重新接入 **SF6 Slots Loader 的额外服装槽位**，只做最小闭环：

1. 安装、更新、卸载官方 SF6 Slots Loader，并显示状态；
2. 在 SF6 的 MOD 库中，把选中的 mod / 合集选项合成为一个额外服装槽位，写入：
   ```text
   <SF6>/reframework/costume_mods/<Character>/<OutfitName>/
     modinfo.ini
     natives/...
   ```
3. 管理 RRM 自己创建的槽位：查看 loader 结果状态、原地更新同名 RRM 槽位、卸载；
4. 只读解析 `reframework/data/SF6_Costumes_Data/outfits.json` 展示“已加载 / 待重启 / 不在上次 loader 结果中”。

不做：Replace original、PAK invalidation、配方/跨 mod 混搭、`manager_parts`/游戏内选项（`costume_options.json`）、Assistant、`costume_mods_nsfw` 的专门管理。RRM 不复制/改写 `manager/` 源码；只使用官方 MIT Slots Loader 包与公开契约独立实现。

## 2. 规则边界

- **游戏原版/DLC PAK**：RRM 自身代码仍不写游戏原版/DLC PAK。安装 Slots Loader 后，loader 在下次游戏启动时自行生成/更新 `re_chunk_000.pak.patch_*.pak`，这是允许的。
- **Loader 来源**：官方完整 zip `SF6_SlotsLoader_v1.42.0.zip`（Wael3rd SF6 Mod Suite `v1.73.5`）：
  - version `1.42.0.1`
  - size `7,195,748`
  - sha256 `601308a195d738b943482dd9254cf1820fdc01fd6c8b7d582598ef67666c8cb6`
  - 下载地址 `https://github.com/Wael3rd/SF6-ModSuite/releases/download/v1.73.5/SF6_SlotsLoader_v1.42.0.zip`
  - 下载走与自更新相同的镜像回退（直连 → `gh-proxy.com` → `ghproxy.net`）；支持从本地官方 zip 安装，本地包同样必须匹配上述大小与 SHA-256，不采用 Manager 的 slim 裁剪包、不动态读取上游 `dependencies.json`。
- **前置**：安装 loader 前必须已安装 REFramework（`PrerequisiteService.IsReframeworkInstalled`）；界面可一键先安装 REFramework 再安装 loader。
- **游戏运行中**：安装/更新/卸载 loader、安装/卸载槽位全部拒绝（`GameProcessGuard.EnsureNotRunning`）。
- **Loader 冲突**：目标位置已有非 RRM 管理/已漂移的同名文件时，第一次调用只返回冲突列表、不写任何文件；用户确认 `allowOverwrite=true` 后，先把被覆盖文件备份到 `data/slots/loader/backups/<timestamp>/` 再覆盖。RRM 在 `data/slots/loader/state.json` 记录版本、SHA-256、安装时间、写入文件清单（相对路径/sha256/size）与最近备份目录。
- **Loader 卸载**：只删除清单中仍存在且 SHA-256 一致的文件；已修改/缺失的不删，保留并报告。绝不删除 `reframework/costume_mods/`、`reframework/costume_mods_nsfw/`、`reframework/data/SF6_Costumes_Data/` 里的用户数据；不递归删目录，只删除空目录可选地跳过。

## 3. 槽位数据与安装

### 3.1 角色识别

`Core/Slots/SlotsCharacterMap.cs` 内置 `esf001..esf022`、`esf025..esf034` 到 loader 角色目录名的映射（Ryu、Luke、…、A.K.I、Rashid、…、Mai、…、Arjun）：

- 优先从选中文件映射后的目标路径中匹配 `esfNNN`（`esf000` 视为共享/中性）。
- 已知角色码聚合为候选角色；出现未知非零角色码时拒绝并提示。
- 多角色时安装弹窗列出角色，让用户选择一个；只写入该角色文件 + 中性文件，其他角色文件跳过。
- 无法识别任何角色（如纯 `.pak` mod 或没有 `esfNNN` 的 natives 文件）时拒绝并提示。
- `modinfo.category` 仅用于界面展示/辅助，不参与目录名决定。

### 3.2 选项合成

- 入口只处理 `natives/...` 文件；忽略其他路径（纯 `.pak` mod 没有可用 natives 会报错）。
- 合成顺序沿用 Fluffy 语义：主文件（根/主变体）先铺，再按选项树顺序应用已选选项；同目标路径由后应用的选项覆盖。
- 目标路径先经 `GameDefinition.MapTargetPath`（旧贴图扩展名改写）。
- 目标角色文件 + 中性文件进入最终集合；其他角色文件跳过。
- 每个选中文件读取后，对候选路径运行现有 `Sf6FixPipeline`（`IsCandidate`/`Apply`，共享一个 `Sf6FixContext`），然后计算最终 SHA-256。
- 生成平坦 `modinfo.ini`：`name=<槽位名>`、`author`、`description`、`version`（取首个非 Dummy 成员，去掉换行），不写 `AddonFor`/`NameAsBundle`。

### 3.3 命名与冲突

- 默认槽位名：单 mod = `variantName` 回退 `name`；合集 = 合集名（`bundleName` 回退首成员名）。
- 允许用户修改；经 `PathNormalizer` 校验单段目录名（禁止 `< > : " | ? *`、控制字符、结尾空格/句点、Windows 保留名、`.`, `..`）。
- 同一角色 + 同名（大小写不敏感）：
  - 已有 RRM 管理的槽位 → 弹窗确认后原地更新（`replaceExisting=true`），保留同一 `Id`；
  - 目录存在但不是 RRM 管理 → 拒绝。
- 同一 mod/合集可重复安装为多个不同名称/选项组合的槽位。

### 3.4 落盘与状态

- 状态文件：`data/state/<gameKey>/slots.json`，记录：
  ```json
  {
    "version": 1,
    "slots": [
      {
        "id": "...",
        "gameKey": "sf6",
        "character": "Mai",
        "characterCode": "esf028",
        "name": "My Outfit",
        "relativeSource": "Mai/My Outfit",
        "sourceKind": "mod|bundle",
        "sourceId": "...",
        "sourceName": "...",
        "selectedModIds": ["..."],
        "optionNames": ["..."],
        "installedAt": "...",
        "updatedAt": "...",
        "files": [ { "path": "natives/...", "sha256": "...", "size": 123 } ]
      }
    ]
  }
  ```
- 写入先在 `<costume_mods>/<Character>/.rrm-slot-<guid>.tmp` 生成完整目录并校验每个文件哈希，再移动到目标目录（更新时先把旧目录改名为 `.rrm-slot-<guid>.old`，替换成功后删除旧目录；失败回滚）。
- 安装/更新后提示“重启游戏生效”。
- 卸载：
  - 目录已不存在 → 直接清除记录；
  - 目录内所有文件路径/哈希必须与记录完全一致且无额外文件，才递归删除该槽位目录并清除记录；
  - 外部修改/额外文件 → 拒绝删除并报告，记录保留（用户手动删除目录后可再卸载清记录）。
  - 不改普通 mod 的启用状态与普通部署 manifest。

### 3.5 Loader 结果状态（只读）

读取 `<game>/reframework/data/SF6_Costumes_Data/outfits.json`（不存在/损坏时视为无结果）：

- 槽位目录文件缺失或哈希变化 → `modified`；
- `outfits.json` 不存在，或槽位 `updatedAt` 晚于文件最后写入时间 → `pendingRestart`；
- `outfits.json` 更新且 `outfits[].source` 匹配 `relativeSource`（忽略大小写和斜杠）→ `loaded`，并带出 loader 的 `label`/`name`；
- 否则 → `notInLastResult`。

绝不改写 `outfits.json`、`registry.json`、`costume_options.json`、`variants.json`。

## 4. Core 服务划分

- `Core/Slots/SlotsCharacterMap.cs`：esfNNN ↔ 角色目录、路径角色提取、角色名校验。
- `Core/Slots/SlotsModels.cs`：`SlotsLoaderStatus`、`SlotsLoaderInstallResult`、`SlotsLoaderUninstallResult`、`SlotInspectionResult`、`SlotCharacterOption`、`OutfitSlotView`、`SlotsStatusReport`、`SlotInstallResult`、`SlotUninstallResult`、持久化记录类。
- `Core/Slots/SlotsLoaderService.cs`：pinned 包信息、状态/冲突/安装/更新/卸载、下载（镜像回退）与本地 zip 校验、备份与清单。
- `Core/Slots/OutfitSlotService.cs`：检查/合成/安装/更新/卸载、角色识别、状态读取、`slots.json` 持久化。
- `Core/Slots/MirrorAssetDownloader.cs`：下载 pinned 资产（直连 + 镜像回退，连接/响应头与无进度读取超时，校验大小与 SHA-256），复用更新下载的超时经验。
- `Core/Protocol/RrmRpcService.cs`：新增 RPC：
  - `slots.status {gameKey}` → `{ loader, slots }`
  - `slots.inspect {gameKey, sourceKind, sourceId, sourceModIds}` → `SlotInspectionResult`
  - `slots.install {gameKey, sourceKind, sourceId, sourceModIds, character, outfitName, replaceExisting?}`（后台任务）→ `SlotInstallResult`
  - `slots.uninstall {gameKey, slotId}` → `SlotUninstallResult`
  - `slots.loader.install {gameKey, packagePath?, allowOverwrite?}`（后台任务）→ `SlotsLoaderInstallResult`
  - `slots.loader.uninstall {gameKey}` → `SlotsLoaderUninstallResult`
- `App/JobRunner.cs`：白名单加入 `slots.install`、`slots.loader.install`。

## 5. 界面

### 设置页


- 新增「SF6 Slots Loader」状态卡片（有 SF6 游戏时显示）：
  - 显示：已安装版本 / 固定版本 / 可更新 / 未安装 / 缺失 REFramework / 游戏运行中 / 被修改文件数；
  - 按钮：安装/更新、卸载（确认）、选择本地官方 zip 安装；
  - 缺 REFramework 时点安装：确认后先跑 `prereq.installReframework` 再跑 `slots.loader.install`；
  - 冲突确认弹窗：列出冲突文件，说明将备份后覆盖，确认后带 `allowOverwrite=true` 重试；
  - 安装/卸载完成后刷新状态并发出 `rrm:changed`。

### MOD库（SF6）

- 工具栏新增「服装槽位」按钮，打开管理弹窗列出全部 RRM 槽位（角色、槽位名、来源、选项、状态、卸载）。
- 详情栏底部在普通「安装/卸载」之外新增「安装为服装槽位」；槽位操作不改变普通安装状态。
- 选中 mod/合集的详情区显示其已安装槽位数量与每个槽位的快捷卸载。
- 安装弹窗：
  - 先调用 `slots.inspect`；缺 loader 时显示引导安装面板（可先装 REFramework 再装 loader，处理冲突确认）；
  - 展示默认名/可编辑输入框、角色单选（多角色时）、警告；
  - 同名 RRM 槽位提示“将更新已有槽位”；确认后调用 `slots.install` 后台任务；
  - 成功后提示重启游戏生效并刷新列表。
- 所有槽位操作在游戏运行中或后台任务中禁用。

## 6. 测试与验证

新增测试（TDD）：

- `SlotsCharacterMapTests`：所有角色码映射、大小写/路径提取、多角色、未知码、esf000 中性。
- `SlotsLoaderTests`：本地官方 zip 安装、哈希不符拒绝、路径越界拒绝、缺 REFramework 拒绝、直连挂起走镜像下载、冲突不落盘并返回列表、确认后备份覆盖、卸载只删未修改文件并保留用户目录、游戏运行中拒绝、更新版本检测。
- `OutfitSlotTests`：单 mod 与合集选项合成覆盖顺序、角色识别/多角色只取分支、旧贴图扩展名改写、纯 pak/无 natives 拒绝、SF6 修复管线应用、同名 RRM 槽位更新/非 RRM 拒绝、外部修改拒绝卸载、`outfits.json` 状态 loaded/pendingRestart/notInLastResult/modified、普通启用状态不受影响、loader 未安装拒绝、游戏运行中拒绝。
- RPC `slots.*` 结构冒烟测试（可用服务直接测试为主）。

验证：`dotnet test` 全量通过（含新增用例）、`npm run build`、`dotnet build src/RRModManager.App -c Release`、Release `--self-test`；真实网络验证 loader 下载镜像回退；必要时浏览器 Mock 检查 UI。
