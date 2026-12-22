# SF6 开发文档（Street Fighter 6）

本文面向维护 RRModManager 的开发者，说明 SF6（Street Fighter 6）的预设、加载链路、部署规则、两代兼容修复（贴图扩展与 CMD CRC）以及排查/升级流程。

- 更新日期：2026-12-18
- 对齐基线：Fluffy Mod Manager **v3.084**（当前最新）
- 适用范围：RE Engine `pak-mods` 模式、`sf6` / `streetfighter6` 预设
- 相关规则：仓库根目录 [`AGENTS.md`](../AGENTS.md)

> 总原则：RRM 只负责“文件从哪来、放到哪、怎么撤”，不负责游戏加载。**不写游戏 `.pak`**；只读打开基础/DLC PAK 仅用于读取参考 CMD、迁移 proof 与当前色板（见 [SF6 修复对齐设计](superpowers/specs/2026-12-18-sf6-fixes-alignment.md)）；松散文件加载交给 REFramework LooseFileLoader。

## 1. 快速索引

| 主题 | 入口 |
|---|---|
| SF6 预设定义 | [`src/RRModManager.Core/Games/GamePresets.cs`](../src/RRModManager.Core/Games/GamePresets.cs) |
| 目标路径映射 / 贴图扩展改写 | [`src/RRModManager.Core/Games/GameDefinition.cs`](../src/RRModManager.Core/Games/GameDefinition.cs) `MapTargetPath` |
| 部署计划（PAK 改名、冲突、CMD 计划哈希） | [`src/RRModManager.Core/Planning/DeployPlanner.cs`](../src/RRModManager.Core/Planning/DeployPlanner.cs) |
| 部署执行（事务、临时文件、校验） | [`src/RRModManager.Core/Deployment/Deployer.cs`](../src/RRModManager.Core/Deployment/Deployer.cs) |
| SF6 CMD CRC 修复（Fluffy 兜底） | [`src/RRModManager.Core/Deployment/Sf6CmdFix.cs`](../src/RRModManager.Core/Deployment/Sf6CmdFix.cs) |
| SF6 修复对齐（只读 PAK、迁移、布局、mip、swatch、mod PAK） | [`src/RRModManager.Core/Sf6/`](../src/RRModManager.Core/Sf6)（`Sf6GameData`、`KpkaArchive`、`Sf6FixPipeline` 等） |
| 内置 RSZ CRC 映射 | [`src/RRModManager.Core/Resources/sf6-rsz-crc.gz`](../src/RRModManager.Core/Resources/sf6-rsz-crc.gz) |
| REFramework（SF6 专用 `SF6.zip`）/ LooseFileLoader | [`src/RRModManager.Core/Prerequisites/PrerequisiteService.cs`](../src/RRModManager.Core/Prerequisites/PrerequisiteService.cs) |
| 游戏运行检测 | [`src/RRModManager.Core/Games/GameProcessGuard.cs`](../src/RRModManager.Core/Games/GameProcessGuard.cs) |
| 导入过滤（`.git` 等） | [`src/RRModManager.Core/Archives/RootDetector.cs`](../src/RRModManager.Core/Archives/RootDetector.cs) |
| SF6 兼容测试 | [`tests/RRModManager.Core.Tests/Sf6TextureRewriteTests.cs`](../tests/RRModManager.Core.Tests/Sf6TextureRewriteTests.cs)、[`Sf6CmdFixTests.cs`](../tests/RRModManager.Core.Tests/Sf6CmdFixTests.cs) |

## 2. 预设与目录规则

`GamePresets.cs` 中 SF6 的预设：

| 字段 | 值 |
|---|---|
| Id | `sf6` |
| DisplayName | `Street Fighter 6` |
| Mode | `DeploymentMode.PakMods` |
| ManagedPaths | `natives`、`reframework`、`*.pak` |
| RequiresReframework | `false`（元数据不强制，但 loose `natives` 实际依赖 REFramework） |
| Aliases | `streetfighter6`、`street-fighter-6` |
| NexusDomain | `streetfighter6` |
| SteamAppId | `1364780` |

### 2.1 受管路径语义

- `natives`：目录前缀，允许 `natives/...` 下的松散文件。
- `reframework`：目录前缀，允许 REFramework 插件目录。
- `*.pak`：单层通配，只匹配游戏根目录的 `.pak`，不跨 `/`。

导入/部署时任何不在此白名单内的文件都会产生 `out-of-scope` 问题；根目录的说明/截图/README 等作为 loose metadata 跳过，不阻塞整单。

### 2.2 SF6 典型文件布局

```text
natives/stm/product/model/esf/esf009/...
natives/stm/streaming/product/model/esf/esf009/...
natives/stm/product/charparam/...
reframework/...
re_chunk_000.pak.patch_001.pak
```

角色 mod 常见文件：

| 扩展 | 含义 |
|---|---|
| `.mesh.230110883` | 模型 |
| `.mdf2.31` | 材质 |
| `.chain.52` | 物理 |
| `.tex.241101895` | 当前贴图版本 |
| `.user.2` | RSZ 数据；`*_cmd*` 为 CMD（颜色/材质配置） |
| `.scn.*` / `.pfb.*` | 场景/预制体 |

## 3. 加载链路与 REFramework

### 3.1 SF6 使用稳定版专用资产

- SF6 从 `praydog/REFramework` 最新 stable release 下载专用资产 `SF6.zip`（当前 `v1.5.9.1`）；
- 其他 RE Engine 游戏同样走 stable 分游戏资产（如 `RE4.zip`、`RE2.zip`）；
- 所有资产都只安装 `dinput8.dll`，不提前解压 `openvr_api.dll` / `openxr_loader.dll` 和 `reframework/` 目录。

### 3.2 安装与 LooseFileLoader

- 识别安装状态看游戏根目录 `dinput8.dll`；
- 安装后自动把 `re2_fw_config.txt` 中的 `LooseFileLoader_Enabled` 设为 `true`；
- 未安装 / 松散加载关闭通过 `games.list` 字段提示：
  - `reframeworkMissing`
  - `looseFileLoaderDisabled`
- 清理只删除 REFramework 运行时文件与 `data/prerequisites/<game>/` 缓存，不动 mod、存档和游戏本体。

### 3.3 游戏运行中保护

`GameProcessGuard` 通过扫描进程可执行文件是否位于游戏目录判断“游戏运行中”。运行期间拒绝：

- 启用/禁用 mod（会触发部署）
- 部署、卸载、恢复
- 前置组件安装/清理

UI 会显示“游戏正在运行”，对应按钮置灰。CLI 返回退出码 `3`。

## 4. 部署模型

### 4.1 计划阶段（`DeployPlanner.Build`）

纯计算、不写磁盘：

1. 读取启用集合与 manifest；
2. 逐文件检查受管路径、越界、来源是否存在；
3. 计算目标路径（`MapTargetPath`）；
4. 处理冲突：
   - 同一 mod 新旧贴图同目标：新扩展优先；
   - 同一 `bundleId` 的合集内选项按启用顺序覆盖；
   - 跨 mod 同路径：整单阻塞；
5. SF6 特殊处理：
   - 根目录 `.pak` 重命名；
   - 旧贴图扩展改写；
   - CMD CRC 修复后的哈希/大小计算；
6. 对比磁盘现状，生成 writes / removes / restores / backups 与 `NextEntries` / `NextOverwritten`。

### 4.2 执行阶段（`Deployer.Execute`）

1. 先写 journal 再动目标文件；
2. 需要覆盖外来文件时先备份原始内容到 `data/backup/<sha256>`；
3. 写入到 `目标文件.rrm-<tx>.tmp`；
4. SF6 CMD 临时文件做 CRC 修复；
5. 计算临时文件 SHA256 与计划哈希校验；
6. 原子移动到目标；
7. 提交 manifest 并清理 journal。

失败时保留 journal，交给 `rrm recover --game sf6` 回滚。

### 4.3 PAK mod 处理

SF6 对根目录 `*.pak` 按启用顺序命名为：

```text
re_chunk_000.pak.patch_001.pak
re_chunk_000.pak.patch_002.pak
...
```

- 已存在的 patch 编号会被跳过；
- manifest 记录源路径到 patch 名的对应关系，重复部署复用同一编号；
- 卸载时按 manifest 删除；
- **RRM 不写游戏原始 `.pak`，也不做 PAK invalidation / Replace original**（只允许只读基础/DLC PAK 获取参考 CMD、proof、当前色板，见 §12.1）；
- `.pak` 内部只做 RSZ 签名迁移（`Sf6ModPakFix`，仅作用于部署的 patch PAK 副本）；mod PAK 内的贴图/CMD/swatch 修复不做（保持 Fluffy 的 loose-only 限制）。

## 5. 兼容修复 A：贴图扩展改写（Fluffy v3.057）

### 5.1 背景

SF6 某次更新后贴图扩展从旧版本变为：

```text
.tex.143230113  →  .tex.241101895
```

真实 SF6 PAK 索引确认：`.tex.241101895` 存在，`.tex.143230113` 不存在。

### 5.2 实现

位置：`GameDefinition.MapTargetPath`。

- 当游戏是 SF6 且目标相对路径以 `.tex.143230113` 结尾（大小写不敏感）时，目标路径替换为 `.tex.241101895`；
- **只改部署目标路径**；压缩包 entry / 来源路径仍保留旧名，按原名读取；
- 其他游戏不受影响；
- 同一个 mod 同时带新旧扩展且目标路径映射后相同时，`DeployPlanner` 选择新扩展，避免旧文件覆盖新文件；
- 计划 notes 会提示“SF6 旧贴图扩展 .tex.143230113 已按 Fluffy v3.057 改写为 .tex.241101895”。

### 5.3 注意

- 只对 loose 文件生效；PAK 内文件不改名；
- 文件名写错的贴图（例如缺少 `.tex.` 的 `*_cemaskout.241101895`）不会被修复，游戏会忽略它，属于 mod 打包问题。

## 6. 兼容修复 B：CMD RSZ CRC 修复（Fluffy v3.081）

### 6.1 背景

SF6 Yasmine 更新（2026-08 初）后，RSZ 中结构定义的 CRC 哈希变化。旧 mod 的 CMD（`*.user.2`）仍写旧 CRC，游戏读取 CMD 时校验失败，表现为角色无法读取/加载异常。Fluffy v3.081 起会在安装 loose mod 时自动重算 CMD 里的 CRC。

### 6.2 处理范围

满足以下全部条件才修复：

- 游戏是 SF6（`PresetId` 或 `Key` 为 `sf6`）；
- 文件路径在 `natives/stm/product/model/` 下；
- 文件名为 `*.user.2`；
- 文件名包含 `_cmd`（大小写不敏感，如 `esf009_002_cmd_000.user.2`、`_cmd_ex_001.user.2`）。

PAK 文件不处理；其他 `.user.2`（不含 `_cmd`）不处理。

### 6.3 二进制布局

CMD 是 USER 文件（magic `"USR\0"`），内含一个 RSZ 段（magic `"RSZ\0"`）。

USER 头（文件偏移）：

| 偏移 | 类型 | 含义 |
|---:|---|---|
| 0 | u32 | magic `0x525355`（`USR\0`） |
| 4 | i32 | resourceCount |
| 8 | i32 | userdataCount |
| 12 | i32 | infoCount |
| 16 | i64 | resourceInfoOffset（文件绝对偏移） |
| 24 | i64 | userdataInfoOffset（文件绝对偏移） |
| 32 | i64 | dataOffset（文件绝对偏移，指向 RSZ 段） |

RSZ 头（相对 RSZ 段起点）：

| 偏移 | 类型 | 含义 |
|---:|---|---|
| 0 | bytes | `"RSZ\0"` |
| 4 | u32 | version |
| 8 | i32 | objectCount |
| 12 | i32 | instanceCount |
| 16 | i64 | userdataCount |
| 24 | i64 | instanceOffset（相对 RSZ 起点） |
| 32 | i64 | dataOffset（相对 RSZ 起点） |
| 40 | i64 | userdataOffset（相对 RSZ 起点） |

InstanceInfo 数组位于 `dataOffset + instanceOffset`，每项 8 字节：

```text
u32 typeId
u32 crc        ← 旧 mod 里是过期的结构 CRC
```

UserdataInfo（若 `userdataCount > 0`）位于 `userdataInfoOffset`，每项 16 字节：

```text
u32 typeId
u32 crc        ← 同样按映射校正
u64 pathOffset
```

修复只改写 CRC 字段（各条目的偏移 `+4`），文件长度、偏移表和数据区完全不变。

### 6.4 CRC 映射

内置资源：

```text
src/RRModManager.Core/Resources/sf6-rsz-crc.gz
```

格式：GZip 解压后为紧凑的有序二元组数组（小端）：

```text
重复 N 次：u32 typeId，u32 expectedCrc
```

- 数据来源：`alphazolam/RE_RSZ` 的 `rszsf6.json`（MIT，见 `Resources/RE_RSZ-LICENSE.txt`）；
- 生成方式：把 JSON 中每个 `typeIdHex -> crcHex` 转成 `uint32` 对，按 `typeId` 升序排列，未压缩 8 字节/条，GZip 后约 1 MB；
- 当前映射约 201,110 条（以资源文件为准）；
- 运行时懒加载一次，二分查找 `typeId`；
- 找不到 `typeId` 的条目保持原样；找不到任何需修复字段时返回未修改。

### 6.5 计划与部署集成

> 2026-12-18 起计划/部署统一走 `DeployPlanner.ApplySf6Fixes` + `Sf6FixPipeline`（见 §12.1）；下面描述的是无游戏 PAK 时仍然保留的 Fluffy v3.081 兜底路径。

`DeployPlanner.ApplySf6Fixes`（旧名 `ApplySf6CmdFixes`）：

- 在构建 `desired` 后，对候选 SF6 文件读取来源内容（压缩包 entry 或目录文件）；
- 调用 `Sf6FixPipeline.Apply`（无参考 CMD 时 `_cmd*.user.2` 内部调用 `Sf6CmdFix.TryFixBytes`）；
- 若修复，更新 `DesiredFile.Sha256/Size` 为修复后的值，并增加计划 note（含 `SF6 修复：...` / `SF6 警告：...`）；具体修复见 §12.1。

这保证 manifest 记录的是**修复后写入内容**的 SHA256，下一次 `plan/deploy` 不会把修复误判成“磁盘被改过”。

`Deployer`：

- 复制来源到临时文件；
- 若目标是 SF6 候选文件（含根目录 `.pak`），用当前游戏上下文再跑一次 `Sf6FixPipeline.Apply` 并写回临时文件；
- 用临时文件哈希校验 `write.Sha256`（即计划中的修复后哈希）；游戏在计划后更新导致结果不一致时校验失败并提示重新部署；
- 通过后才移动到目标。

真实样本（`Cammy Ult Freyna C2 Swap ... 2313 ...`）：

- Main files 内有 12 个 CMD；
- 每个 CMD 有 3 条 `app.CostumeMaterialData.MaterialData`（typeId `0x9e32f1f4`）：
  `0x66c86e7a → 0x4d532a61`；
- 修复并部署后目标 CMD 已确认全部为 `0x4d532a61`，再次 plan 为 no-op。

### 6.6 游戏更新后的映射维护

游戏补丁后 RSZ 结构 CRC 可能变化，内置映射会过期。更新流程：

1. 从 [alphazolam/RE_RSZ](https://github.com/alphazolam/RE_RSZ) 取最新 `rszsf6.json`；
2. 生成映射（PowerShell/Python 均可，核心是 `typeId` 转 uint32、`crc` 转 uint32、排序、GZip）；
3. 替换 `src/RRModManager.Core/Resources/sf6-rsz-crc.gz`，确认 `RE_RSZ-LICENSE.txt` 仍在（MIT 要求保留许可）；
4. 跑 `Sf6CmdFixTests` 和真实样本回归；
5. 每次发布新映射都写进 CHANGELOG。

## 7. 兼容修复 C：Fluffy v3.084 垃圾文件忽略

`RootDetector.IsJunk` 在导入/扫描时忽略：

- macOS 元数据：`__MACOSX/...`、`.DS_Store`；
- Windows 缩略图：`Thumbs.db`；
- Git 元文件/目录：`.git/`、`.gitignore`、`.gitattributes`、`.gitkeep`；
- IDE 目录：`.vs/`。

被忽略的文件不会进入文件清单，也不会因“不在受管路径”把整单阻塞。根目录 `modinfo.ini`、截图、readme 等 loose metadata 另有 `IsLooseMetadata` 跳过逻辑。

## 8. 预览图与 `Images/`

虽然不是加载链路的一部分，但 SF6 mod 预览遵循统一规则：

1. `modinfo.ini` 的 `screenshot`/`preview`/`image`/`thumbnail` 字段；
2. 根目录 `screenshot.*` / `preview.*` / `thumbnail.*`；
3. 根目录 `Images/` 第一张图片（自然排序：`1, 2, 10`；支持 jpg/jpeg/png/webp/gif）。

旧 mod 缺少 `PreviewFile` 时，`RrmSession.EnsureModPreview` 在首次查看预览时从来源压缩包或 `Mods/<id>/files` 提取并缓存。mod 删除时 `ModLibrary` 会清理 `data/cache/previews/<game>/` 中不再被索引引用的预览图。

## 9. 常用操作

### 9.1 CLI

```powershell
# 注册 SF6（预设会自动填 mode/managedPaths/NexusDomain/SteamAppId）
rrm game add sf6 --dir "D:\Program Files (x86)\Steam\steamapps\common\Street Fighter 6" --preset sf6

# 导入普通压缩包 / Fluffy 目录或压缩包
rrm import "D:\Downloads\MyMod.zip" --game sf6
rrm import-fluffy "D:\Downloads\FluffyMods" --game sf6 --list
rrm import-fluffy "D:\Downloads\FluffyMods" --game sf6 --all

# 启用/停用
rrm enable <modId> --game sf6
rrm disable <modId> --game sf6

# 查看计划、部署、状态、卸载、恢复
rrm plan --game sf6
rrm deploy --game sf6
rrm status --game sf6 --json
rrm purge --game sf6
rrm recover --game sf6
```

> 写命令必须没有其他 RRModManager 进程持有数据锁；游戏运行中 `deploy/purge` 会被拒绝（退出码 3）。REFramework 安装/清理在 GUI 设置页操作。

### 9.2 GUI / JSON-RPC 关键方法

| RPC | 用途 |
|---|---|
| `games.presets` / `games.list` | 预设与已注册游戏（含 REF/目录/松散加载状态） |
| `games.register` | 按预设注册（选目录） |
| `prereq.installReframework` | 下载并安装 SF6 稳定版专用 `SF6.zip` REFramework |
| `prereq.enableLoose` | 开启 `LooseFileLoader_Enabled` |
| `prereq.cleanup` | 清理 REFramework 及下载缓存 |
| `mods.import` / `mods.list` / `mods.enable` | 导入/列表/启用 |
| `plan.get` / `deploy.run` / `purge.run` | 计划/部署/卸载 |
| `mods.preview` | 读取（必要时补提取）预览图 |

### 9.3 数据目录

```text
Games/sf6/Mods/                     来源压缩包与目录 mod 文件
Games/sf6/mods.json                 mod 索引
data/config/games/sf6.json          游戏注册
data/state/sf6/manifest.json        部署记账
data/state/sf6/selection.json       启用集合
data/state/sf6/journal.jsonl        未完成事务
data/backup/<sha256>                被覆盖游戏原文件的备份
data/cache/previews/sf6/            mod 预览缓存
data/prerequisites/sf6/             REFramework 下载/安装状态
data/logs/ui.log                    启动/更新/错误日志
data/updates/                       自更新临时目录（重启后清理）
```

## 10. 测试与验证

### 10.1 既有测试

```powershell
dotnet test --filter "FullyQualifiedName~Sf6TextureRewriteTests"
dotnet test --filter "FullyQualifiedName~Sf6CmdFixTests"
dotnet test --filter "FullyQualifiedName~GamePresetsTests"
dotnet test --filter "FullyQualifiedName~RootDetectorTests"
dotnet test --filter "FullyQualifiedName~DeployTests"
dotnet test --filter "FullyQualifiedName~PrerequisiteTests"
```

`Sf6CmdFixTests` 覆盖：

- 旧 CRC 字段原地更新、长度不变；
- 再次处理幂等；
- 仅 SF6 model 下 `*_cmd*.user.2` 命中；
- 部署从压缩包读取、写修复后内容、manifest 记录修复后哈希、再次 plan 无需重写、purge 删除。

### 10.2 本地真实 SF6 验证清单

1. 注册 SF6，安装 REFramework（稳定版专用 `SF6.zip`），确认根目录有 `dinput8.dll` 且 `re2_fw_config.txt` 中 `LooseFileLoader_Enabled=true`；
2. 导入并启用含旧 `.tex.143230113` 的测试 mod，检查 `deploy` 输出与 `natives` 下 `.tex.241101895` 文件存在、旧扩展不存在；卸载后文件删除；
3. 导入含旧 CMD 的 mod，执行 `rrm plan --game sf6`，确认出现“SF6 旧 CMD 结构 CRC 已按 Fluffy v3.081 修复（N 个文件）”；部署后检查目标 CMD 的 typeId `0x9e32f1f4` CRC 为当前映射值；
4. 启动游戏，开启对应角色服装，确认角色/贴图正常加载；再关闭 mod 卸载，确认游戏恢复原样；
5. 游戏运行期间尝试启用/部署，确认被拒绝且无文件改动。

检查 CMD 的 CRC（Python 片段）：

```python
import struct, sys
b = open(sys.argv[1], 'rb').read()
data = struct.unpack_from('<q', b, 32)[0]
_, _, _, count, _, inst_off, _, _ = struct.unpack_from('<IIiiqqqq', b, data)
pos = data + inst_off
for i in range(count):
    tid, crc = struct.unpack_from('<II', b, pos + i * 8)
    if tid == 0x9e32f1f4:
        print(hex(crc))
```

### 10.3 手工排查

| 现象 | 检查点 |
|---|---|
| 贴图不显示 | 是否有旧 `.tex.143230113`；REF 是否安装且 `LooseFileLoader_Enabled=true`；目标文件是否在 `natives`；是否被其他 mod 冲突阻塞；游戏是否重启过 |
| 角色无法读取/加载失败 | 是否含旧 CMD；`plan` 是否出现 CMD 修复提示；用上面的 Python 检查 `0x9e32f1f4` CRC；是否选齐 Fluffy 的 Main files + 选项；是否 PAK 内 CMD（不修复） |
| 根目录 `.pak` 不生效 | 检查 manifest 中的 patch 名称与序号；确认没有 PAK invalidation/RE Framework 设置问题；不要把 loose 修复规则套到 PAK 内部 |
| 导入报 out-of-scope | 文件不在 `natives` / `reframework` / 根 `*.pak`；图片/说明/README 应被 loose metadata 跳过；`.git`/`.vs` 应被忽略 |
| 部署被拒绝 | `plan` 查看 `conflict` / `blocked` / `missing-source` / `game-directory-missing`；游戏运行中会直接拒绝 |
| 启动黑屏/日志 | `data/logs/ui.log` 查看启动阶段；更新重启问题会清理 `data/updates` 并等待旧进程退出 |

## 11. 维护流程（Fluffy 更新时）

1. 查看 Fluffy 最新版本号与 change-log（压缩包内 `change-log.txt` / `Data/Version/modmanager.txt`）；
2. 筛选与 SF6、RE Engine loose 安装、PAK、导入过滤相关的行为变化；
3. 更新：
   - `GamePresets.cs` / `GameDefinition.cs`（路径映射、预设数据）
   - `DeployPlanner.cs` / `Deployer.cs` / `Core/Sf6/`（部署行为与修复管线）
   - `Resources/sf6-rsz-crc.gz`（RE_RSZ 映射）
   - 文档与测试（`Sf6TextureRewriteTests`、`Sf6CmdFixTests`、`Sf6PaksTests`、`Sf6FixesTests`、`Sf6DeployFixTests` 等）；
4. 运行全量测试、Web / App 构建、`--self-test` 和本地真实 SF6 回归；
5. 先发测试版验证，再发正式版。

## 12. 已知限制

- RRM 自身不写游戏原版/DLC `.pak`，不做 PAK invalidation / Replace original；已接入官方 SF6 Slots Loader 管理与额外服装槽位（loader 启动时自行生成 patch PAK，槽位写入 `reframework/costume_mods`）；mod `.pak` 内仅做 RSZ 签名迁移，颜色/mip/swatch 不做；
- 依赖游戏事实的修复（RSZ proof 确认、2023 CMD 布局、allow-list CRC、swatch）需要可读的游戏 PAK 与当前参考文件；不可用/未确认/结构不支持时保持原样并告警，其中 `_cmd*.user.2` 的 CRC 仍走内置 Fluffy v3.081 映射兜底；
- 内置 `sf6-rsz-crc.gz` 仍随 RRM 发版维护（无参考 CMD 时兜底）；有参考 CMD 时以游戏当前文件为准；
- 2023 布局/CRC 转换只处理已识别的 CMD 颜色字段布局；字段结构真正不兼容的 mod 仍需作者更新；
- 贴图扩展只改目标路径，不修复 mod 内拼写错误的文件名；
- `*.pak` 只支持游戏根目录单层通配，不支持子目录 PAK；
- 额外服装槽位的最小闭环见 [2026-12-22 SF6 Slots Loader 集成设计](superpowers/specs/2026-12-22-sf6-slots-loader-integration.md)；不做 Replace original/PAK invalidation/配方混搭/游戏内选项；修复管线本身不依赖 loader 运行。

## 12.1 2026-12-18 修复对齐

在 Fluffy v3.084 兼容基线之外，按 Slotsloader Manager 对齐的修复已落地（设计见 [2026-12-18 设计](superpowers/specs/2026-12-18-sf6-fixes-alignment.md)）：

- **只读游戏 PAK**：`Core/Sf6/KpkaArchive` 只读解析 KPKA v4（stored/deflate/SharpCompress ZStandard）；`Sf6GameData` 读取 `re_chunk_000.pak` + `dlc/*.pak` 中的参考 CMD、迁移 proof、当前色板；无任何 PAK 写入方法。
- **统一修复管线** `Sf6FixPipeline`（计划阶段算修复后哈希，部署阶段对临时文件重复执行并校验）：
  1. RSZ 类型签名迁移（6 条：2026-12-17 的 5 条 + Aokigahara 1 条，仅 proof 确认后应用；`.scn.20`/`.pfb.17`/`.user.2`）；
  2. CMD 颜色文件：有参考 CMD 时做 2023 版布局转换、allow-list `0x9E32F1F4` CRC 升级并对其他过期类型告警；无参考时保留 `Sf6CmdFix` 内置 Fluffy 映射兜底；
  3. TEX mip 表 row pitch/offset/size 修复（头部快速判定，不重编码像素）；
  4. 选人界面 swatch 文件按游戏当前同路径文件重建，只复制 mod 的颜色 ID；
  5. mod patch PAK 副本内部 RSZ 签名迁移（修复条目 raw deflate 追加到末尾并重指向条目行；不碰游戏原版 PAK 与 staging 源）。
- **Slots Loader 与槽位**：2026-12-18 一度移除 loader 安装与额外槽位；2026-12-22 重新接入官方 Slots Loader 1.42.0.1 管理、额外服装槽位与只读 `outfits.json` 状态展示（设计见 [2026-12-22 集成设计](superpowers/specs/2026-12-22-sf6-slots-loader-integration.md)）。修复管线仍在部署/写槽位时离线完成，不依赖 loader 运行。
- 测试入口：`Sf6PaksTests`、`Sf6FixesTests`、`Sf6DeployFixTests`。

## 12.2 相关对比文档

- [RRM 与 Slotsloader Manager 对比](sf6-slotsloader-comparison.md)：额外服装槽位 loader、2026-12-17 RSZ 签名迁移清单、许可边界与分阶段集成方案。

## 13. 术语

| 术语 | 含义 |
|---|---|
| loose file | 直接放在游戏目录 `natives/...` 的松散文件，由 REFramework LooseFileLoader 加载 |
| PAK mod | `.pak` 补丁包，由游戏/RE Engine 加载；RRM 只重命名放到根目录 |
| REFramework | RE Engine 插件框架；其 LooseFileLoader 让游戏读取 `natives` 覆盖文件 |
| CMD | 角色服装颜色/材质配置，`.user.2`（RSZ/USER 二进制） |
| RSZ | RE Engine 序列化结构格式；实例信息包含 typeId 与结构 CRC |
| CRC 哈希 | RSZ 结构定义指纹；游戏补丁后可能变化 |
| Fluffy | Fluffy Mod Manager 5000，SF6 mod 安装行为对齐基线 |
