# SF6 修复能力对齐 Slotsloader（设计）

- 日期：2026-12-18
- 状态：已批准并实现；2026-12-18 后续确认移除 Slots Loader 安装与远端 pin 逻辑（原 §5 取消，其余修复管线保留）
- 关联：[RRM 与 Slotsloader Manager 对比](../../sf6-slotsloader-comparison.md)、[SF6 开发文档](../../sf6-development.md)
- 上游基准：`ZZtaii/slotsloader-manager`；Slots Loader `1.42.0.1` / SF6 Mod Suite release `v1.73.5`

## 1. 决策与范围

2026-12-18 确认的四个决定：

| 问题 | 决定 |
|---|---|
| 是否允许读取游戏 `.pak` | **允许只读**：可读基础 PAK 与 DLC PAK 中的参考文件、proof、当前色板；**仍禁止写入/清零/失效化游戏 PAK** |
| 修复对齐范围 | RSZ 签名迁移保持优先；**同时排期** 2023 版 CMD 布局转换、贴图 mip 表修复、选人界面 swatch 修复，行为对齐 Slotsloader Manager |
| 额外服装槽位 | **不接入**：不做 `costume_mods` 部署、槽位 UI、`outfits.json`、配方/助手、Replace original |
| Slots Loader 安装 | **不安装**、不读取远端批准清单（2026-12-18 后续决定；修复管线不依赖 loader） |

补充确认（2026-12-18 第二轮及后续）：

- **mod `.pak` 内部修复也纳入本次范围**（对齐 `PakModFixes.UpgradePak`）：只重写 RRM 部署出来的 mod patch PAK 副本（临时文件/计划哈希），不碰游戏原版 PAK，也不改 staging 源文件。
- 后续确认不使用额外服装槽位后，移除官方 Slots Loader 安装/更新、远端 pin 清单、RPC 与设置页卡片；原 §5 内容仅作历史记录，不实现。

明确不做：

- 不写游戏 PAK（含基础/DLC PAK 的 hash 失效、TOC 改写、`re_chunk_000.pak` 内修补）；mod patch PAK 内部修复是唯一例外，且只发生在 RRM 自己部署的副本上。
- 不安装/卸载/更新 Slots Loader，不写入 `data/slotsloader/`，不创建/管理 `reframework/costume_mods/` 槽位。
- 不做 Replace original / PAK 替换 / 配方 / 混搭 / 游戏内选项（`manager_parts`）/ Fluffy 迁移 / 助手。
- 不做 Slotsloader Manager 里未列入本次范围的修复（`SwapRepairs`、`MaterialUpdate` 等）；mod PAK 内只做 RSZ 签名迁移，不做颜色/swatch/mip 修复。
- 不复制 `manager/` 源码；仅按公开文档、MIT 的 Loader 源码（`patch.cpp` / `crc_migrations.hpp` 等）与可观察行为独立实现。涉及 MIT 来源的算法表在源码头部注明出处与许可。

## 2. 只读游戏 PAK 层

新增 `src/RRModManager.Core/Sf6/`（命名空间 `RRModManager.Core.Sf6`，测试可经 `InternalsVisibleTo` 访问）：

| 文件 | 职责 |
|---|---|
| `KpkaArchive.cs` | 只读打开 KPKA v4 PAK、校验头与条目表、按 Murmur3 路径哈希查找、读取并解压单个条目、零哈希行的 fallback 查找 |
| `Sf6GameData.cs` | 发现并打开 `re_chunk_000.pak` 与 `dlc/*.pak`；读取参考 CMD 得到当前 CRC 映射；提供按路径读取游戏当前文件；汇总迁移 proof 确认结果 |
| `Sf6Migrations.cs` | 6 条 RSZ 类型签名迁移表、SCN/USR/PFB 实例表解析与替换 |
| `Sf6ColourFix.cs` | CMD 颜色文件解析/重写、2023 版布局转换、allow-list CRC 升级 |
| `Sf6TextureFix.cs` | TEX mip 表检查与修复 |
| `Sf6SwatchFix.cs` | 选人界面 swatch 文件的解析与按游戏当前文件重建 |
| `Sf6ModPakFix.cs` | 对部署的 mod patch PAK 副本做 KPKA v4 条目重打包式 RSZ 签名迁移 |
| `Sf6FixPipeline.cs` | 按路径/内容调度上述修复，返回修复后的字节、改动计数与提示/警告；计划与部署共用 |

### 2.1 KPKA v4 读取规则

- 只读打开：`FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete`；不提供任何写方法。
- 头 16 字节：`KPKA`，major byte=4，minor byte，features `u16` 必须为 0（不支持加密/扩展表），count `u32`，fingerprint `u32`。
- 条目表：`count * 48` 字节，必须不超出文件；逐条校验 `offset >= 16 + count*48`、`compressedSize >= 0`、`decompressedSize >= 0`、`offset + compressedSize <= fileLength`，任一条越界即视为该 PAK 不可用。
- 路径哈希：`murmur3_32`（seed `0xFFFFFFFF`）分别计算规范化路径（去首尾空白、`\`→`/`、压缩连续 `//`）的 UTF-16LE 小写与大写字节；低 32 位为小写哈希、高 32 位为大写哈希。查找用 `(upper << 32) | lower`。
- 压缩：读取 `attributes & 0xFF`（兼容低 4 位）：`0` 直接存储；`1` raw deflate（失败时跳过 2 字节 zlib 头重试，用 `System.IO.Compression.DeflateStream`）；`2` zstd，用 SharpCompress 1.0.0 自带的 `SharpCompress.Compressors.ZStandard.DecompressionStream`（已确认存在，无需新增 NuGet 依赖）。解压后长度必须等于 `decompressedSize`；单条目解压大小上限 512 MB，参考/proof/swatch 读取上限 64 MB。
- 零哈希行（被其他管理器失效化的行）：表按哈希排序，若目标哈希不存在，收集夹在相邻有效哈希之间、或首尾的零哈希行作为 `TurnedOffCandidates`；表不是有序时返回空。
- 单条损坏/不支持的 PAK 只标记为不可用并记录原因，不使计划崩溃。

### 2.2 游戏事实来源（`Sf6GameData`）

- 打开顺序：`<game>/re_chunk_000.pak` → `<game>/dlc/*.pak`（按文件名排序）。不读取 patch PAK 作为游戏参考。
- 参考 CMD：`natives/stm/product/model/esf/esf001/001/esf001_001_cmd_000.user.2`。解析其 USER/RSZ 实例表，跳过索引 0，得到 `type → crc` 的当前签名映射（`CurrentCrcs`），并保留参考字节供 2023 布局模板使用。
- 参考 CMD 被替换/失效时的 fallback（与 Slotsloader 一致）：
  1. 在基础 PAK 的零哈希候选中找上述路径；若恰有一个可读且包含 `0x9E32F1F4` 签名的颜色文件，则用它作为 `CurrentCrcs` 与布局模板；
  2. 否则扫描其他角色 `esfNNN/001/esfNNN_001_cmd_000.user.2`（跳过 `esf001`）取第一个可读颜色文件的 `CurrentCrcs`；此时**不**提供布局模板（`ReferenceCmd = null`）。
- 不可用情形（文件缺失、非 KPKA v4、损坏、无参考 CMD）返回带原因的 `Unavailable`；依赖游戏事实的修复跳过并给出计划提示，不阻塞部署。
- 生命周期：每次 `Build`/`Deploy` 按需创建一个上下文，使用后释放文件句柄；不做跨操作持久缓存。游戏 PAK 在计划与执行之间变化时，由部署阶段的哈希校验拦截（见 §4）。

## 3. 修复管线

统一由 `Sf6FixPipeline.Apply(path, bytes, context)` 执行，按顺序匹配并返回结果。

### 3.1 RSZ 类型签名迁移（最高优先级）

适用于松散文件且路径后缀为 `.scn.20`、`.pfb.17`、`.user.2`（不处理 mod `.pak` 内条目）。

实例表定位（与 `PakModFixes.InstanceTable` 等价）：

- 前 3 字节为 `SCN`（指针在偏移 56）、`USR`（偏移 32）或 `PFB`（偏移 48），第 4 字节必须为 0；
- 指针 `R` 处为 `RSZ\0`，版本 `u32` 必须为 16；`instances = u32@(R+12)` 范围 1..1,000,000；`instOffset = u64@(R+24)`、`dataOffset = u64@(R+32)`；
- `instOffset + 8*instances <= remaining`、`dataOffset >= instOffset + 8*instances`、`dataOffset <= remaining`；首对实例 `(type, crc)` 必须为 `(0, 0)`；
- 实例表位于 `R + instOffset`，每项 8 字节 `(typeId, crc)`。

迁移表（`Sf6Migrations.cs`，proof 路径同时写入代码表）：

| Type ID | 类型名 | 旧 CRC | 新 CRC | 代表 proof |
|---|---|---|---|---|
| `0x3F832FE5` | `app.battle.assets.FighterVisualHolder.SettingData` | `0x893E9FE8` | `0xCC9959AF` | `natives/stm/product/charparam/esf/esf000/esfcmn000.scn.20` |
| `0xC413D9AC` | `app.battle.assets.PartsContainer` | `0xCABE6DEF` | `0x5F13DAA9` | `natives/stm/product/charparam/gmnp/gmnp003/battle_ud/gmnp003v00_model_parts.user.2` |
| `0x7B5E12C1` | `app.PlayerBehavior` | `0x78DAECB8` | `0xBE765A4D` | `natives/stm/product/charparam/gmnp/gmnp005/prefab/gmnp005v00.pfb.17` |
| `0x833D12F9` | `app.worldtour.WTNpcVisualAttachedData` | `0xE0F1B24B` | `0xE1F72E6E` | `natives/stm/product/model/npc/prefab/npc5 c/npc5196_00.pfb.17` |
| `0x019A4058` | `app.worldtour.WTAttachmentController` | `0x6ABFC452` | `0x41AB49E4` | `natives/stm/product/charparam/attachment/lhand_atc030/lhand_atc030.pfb.17` |
| `0x6F2DDD5A` | `app.worldtour.om.WTCityOMSetter` | `0x2282AF4F` | `0x630E72C4` | `natives/stm/product/level/scene/wtc/wtc0400/control/area/wtc0400_48.scn.20` |

每行完整保留 3 个 proof 路径（见上游 `crc_migrations.hpp`）；确认规则：按顺序找第一个存在于游戏 PAK 且可解析的 proof 文件，要求其中出现该 `typeId`，且所有该类型的实例 CRC 都等于新 CRC 才确认。未确认的行绝不改写；若 mod 文件含未确认的旧 CRC，保留并输出警告。

替换规则：仅当 `(typeId, crc) == (row.Type, row.Old)` 且该行已确认时写为 `row.Current`；其他 CRC 不动；无命中时返回未修改。

### 3.2 CMD 颜色 CRC 与 2023 版布局

- **有游戏参考 CMD 时**（对齐 Slotsloader）：对 `.user.2`（先做迁移；swatch 路径走 §3.4）执行：
  - 若文件可按 CMD 颜色布局解析且存在旧 `Cloth`（`type=0x9F67268B` 且只有 3 个字段，旧 CRC `0xDE6D6D63` = 3731713379），且参考 CMD 可解析并含一个 5 字段 `ShellFurColor`（`0x739A9342`，其 5 个引用指向无引用的纯值实例）→ 执行 2023 布局转换：
    - 对每个旧 `Cloth`，在其前面插入 5 个 fur 值实例 + 1 个 `ShellFurColor` 实例（引用重映射到新索引）；为 `Cloth` 追加第 4 个字段 `ClothFur_Color` 引用新 `ShellFurColor`；
    - 所有对象引用与字段引用按插入位置重编号；其他实例内容不变；
    - 按规范布局重写（`USR` 头 + `RSZ` 头保留，对象表在 `R+48`，实例表紧随，数据区 16 字节对齐，字段 4 字节对齐，字符串写 `u32 字符数 + UTF-16LE 字节`）；更新实例表、`R+12` 实例数、`R+32/R+40` 数据偏移；对所有 `type` 用 `CurrentCrcs` 更新 CRC；
    - 输出后用同一解析器再解析校验；校验失败则保留原文件并警告。
  - 否则（或布局转换不适用）：只对 allow-list 类型 `0x9E32F1F4`（`app.CostumeMaterialData.MaterialData`）把错误 CRC 改为 `CurrentCrcs[type]`；其他类型与 `CurrentCrcs` 不一致时保留原值并提示 stale 警告（不盲目改写）。
- **无游戏参考时**（游戏 PAK 不可用/无参考 CMD）：保留现有 `Sf6CmdFix` 的 Fluffy v3.081 行为作为兜底（内置 `sf6-rsz-crc.gz` 映射，针对 `natives/stm/product/model/**/*_cmd*.user.2`），并在计划提示中说明“游戏 PAK 不可用，2023 布局/色板/签名迁移未执行”。已有 `Sf6CmdFixTests` 的构造样本继续走该兜底路径。

CMD 布局类型表（19 个类型，字段记号：`b` Bool 1 字节、`w` 4 字节值、`o` 对象引用、`O` 对象引用数组、`s` UTF-16 字符串；来自 MIT 的 Slotsloader `patch.cpp`，在源码注释注明出处）：

```text
6785D3D6 O          9E32F1F4 wO         D01D4C14 sOoo       123A0E06 bwo
AC2691C9 ooo        E6B613FB ooo        9F67268B oooo       739A9342 oooooo
87BC25ED oo         7FB59D14 ooooooooo   77577F78 bw         016461B0 bw
2C5538DD bw         982FBF08 bw         B7CFCBED bw         F3356698 bw
F4F30DEB bw         9D1C5550 bwwww      9F67268B(旧CRC DE6D6D63) ooo
```

解析约束：`USR\0` 头长度 ≥48；`RSZ` 位于 `R`；`userdataCount == 0`、`dataOffset == userdataOffset`、`instOffset == 48 + 4*objectCount`、`instanceCount >= 1`、数据区恰好读到文件末尾；任一不满足或未知类型布局则解析失败（不改写）。

### 3.3 贴图 mip 表修复

适用于内容以 `TEX\0` 开头的部署文件（实现按扩展名 `.tex.*` 预筛，最终以魔数判定；不依赖游戏 PAK）。

- 头部（≥40 字节）：`width=u16@8`、`height=u16@10`、`images=byte@14`（0 按 1）、`mipCount=byte@15 / 16`、`format=i32@16`。
- DXGI 单位表（与 Slotsloader 一致）：BC 块格式 8 字节（70/71/72/79/80/81）或 16 字节（73..78、82..84、94..99）；像素格式 16（2）、8（10）、4（24/26/28/29/87/88/91）、2（49/56）、1（61）；其他格式不处理。
- 每个 level（`at = 40 + 16 * (image * mipCount + i)`）：`mw=max(1,w>>i)`、`mh=max(1,h>>i)`；块格式 `row=ceil(mw/4)*unit`、`rows=ceil(mh/4)`；像素格式 `row=mw*unit`、`rows=mh`。合法条件：`pitch >= row && size == pitch*rows`。
- 修复 A（逐 level，含多 image）：若 `size == row*rows`，仅把 `pitch` 改回 `row`（不改偏移/数据）。
- 修复 B（仍有坏 level 且 `images == 1`）：从首 level 的偏移起按紧凑 size 顺序累加，若总结束偏移恰好等于文件长度，则重写每级 `offset/pitch/size`；否则保留并报告“mip 表损坏，无法修复”。
- 头部读取上限 64 KB；仅当需要修复时才读取/重写完整文件（计划阶段可用文件头快速判定无改动）。

### 3.4 选人界面 swatch 修复

- 路径匹配：`^natives/stm/product/gui/data/selectfighteruidata/data/\d{3}/selectfighteruidata\d{3}_\d{2}\.user\.\d+$`（忽略大小写）。
- 解析：USER 指针在偏移 32；`RSZ` 版本 16；`objectCount == 1`、`userdataCount == 0`、`instanceCount` 在 3..4096；实例 0 为 `(0,0)`；实例 1..ic-2 必须全部为 `(0x5ACE8765, 0x676CF10B)`；最后一项必须为 `(0xA79B54DB, rootCrc)`，`rootCrc` 只认旧 `0x02CC614B` 或当前 `0x30F82F2F`。
- 数据区：`n = instanceCount - 2` 行，每行 12 字节（`id u32` + 两个 4 字节颜色）；随后是 `costume u32` + `tail` 填充（旧 4 字节、当前 8 字节）；随后 `count u32 == n` 与 `n` 个 `1..n` 的 ID 列表，且精确结束于文件末尾；行 ID 不得重复。
- 若 mod 的 `rootCrc` 已是当前值 → 不改。否则读取游戏同路径当前文件：必须可由同一解析器解析、`rootCrc==0x30F82F2F`、`costume` 相同、mod 的每个颜色 ID 都存在于游戏文件；满足则克隆游戏当前文件，把 mod 每个颜色 ID 的 8 字节颜色复制到游戏文件对应行 `+4` 处。否则保留原文件并警告“swatch 文件未更新，选人颜色可能不正确”。
- swatch 路径命中后结束该文件的颜色修复，不再进入 §3.2。

### 3.5 管线顺序

1. 目标路径为游戏根目录的 `*.pak`（部署后的 `re_chunk_000.pak.patch_NNN.pak`）：走 §3.6 mod PAK 修复，结束。
2. 路径后缀 `.pfb.17`：仅做签名迁移，结束。
3. 路径后缀 `.scn.20`：仅做签名迁移，结束（不实现 `SwapRepairs`）。
4. `.user.2` / `USR` 内容：签名迁移 → swatch 路径则 swatch 修复并结束 → CMD 布局/allow-list CRC（或 §3.2 无参考时兜底），结束。
5. 内容以 `TEX\0` 开头：mip 检查/修复，结束。
6. 其他文件：不处理。
7. 已有 `.tex.143230113 → .tex.241101895` 路径改写保持不变（在 `GameDefinition.MapTargetPath`）。

### 3.6 mod `.pak` 内部 RSZ 签名迁移

对齐 `PakModFixes.UpgradePak`，只处理 SF6 部署到游戏根目录的 mod PAK 副本（RRM 会改名为 `re_chunk_000.pak.patch_NNN.pak`）：

- 入口校验：KPKA 头、major==4、features==0，条目表能解析（同 §2.1 的边界校验），否则原样返回。
- 仅处理解压后 64 字节..64 MB 的条目；按压缩属性预筛：存储条目直接看魔数；deflate 条目先解前 4 字节判断魔数（raw deflate 或跳过 2 字节 zlib 头）；zstd 条目大于 16 MB 跳过，否则解压整个条目后判断。
- 内容魔数只认 `SCN\0` / `USR\0` / `PFB\0`，能解析实例表且存在命中 §3.1 迁移表的旧 CRC 时才处理；确认规则与 §3.1 相同（proof 未确认则不改写并输出 stale 警告）。
- 改写方式保持“其余字节不动”：把修复后的完整条目按 raw deflate 重新压缩，追加到原 PAK 末尾，并把对应条目行（`16 + i*48`）的 `offset`、`compressedSize`、`decompressedSize` 与 `attributes`（仅压缩位改为 `1`，保留高位）重写；不重新排列其他条目、不改文件头/指纹、不改原条目数据。
- 输出重新校验头部与表边界；任一步失败则保留原 PAK 并警告。文件大小上限 512 MB，超过则跳过并提示。
- 该修复不进入游戏原版 PAK；仅作用于计划读取的 mod 源字节（计算的修复后哈希/大小）与部署临时文件。

## 3.7 计划与部署中的 mod PAK

- `DeployPlanner` 对 SF6 根目录 `.pak` 目标同样跑 `Sf6FixPipeline`（根据目标路径 `.pak` 判定），修复后哈希/大小写入 `DesiredFile`/manifest；`Deployer` 在临时文件上重复同一管线并校验哈希。
- 现有 PAK 改名、编号分配、冲突与卸载逻辑不变；修复后字节可能变长，但游戏加载的 patch PAK 数量/编号不变。

## 4. 计划与部署集成

- `DeployPlanner.ApplySf6CmdFixes` 改为 `ApplySf6Fixes`：
  - 仅 `game.IsSf6` 且存在候选文件时创建 `Sf6GameData` 上下文；从源文件或 `PackageSource` 读取候选字节，调用 `Sf6FixPipeline`；
  - 有改动时更新 `DesiredFile.Sha256/Size` 为修复后值（字节长度可能因 2023 布局/Swatch 重建变化）；聚合修复与警告到 `PlanProblem`/`notes`（不因“不支持/未确认/游戏 PAK 不可用”阻塞部署，只有来源读取失败沿用 `MissingSource`）；
  - 候选预筛：根目录 `.pak`（mod patch PAK 修复）、路径后缀 `.user.2`、`.scn.20`、`.pfb.17`、`.tex.<数字>`；纹理可先读头部快速判定，只有需要修复时才计算完整修复后哈希。
- `Deployer`：
  - 部署临时文件写好后，对 SF6 全部 `PlannedWrite` 按同一路径与当前游戏上下文跑 `Sf6FixPipeline`；结果写回临时文件后再做 SHA-256 校验；
  - 计划与执行之间若游戏 PAK 变化导致修复结果不同，现有校验会失败并提示重新计划（`SF6 修复结果与计划不一致，请重新部署`），不写入错误内容；
  - 非 SF6 游戏完全不走该管线。
- manifest 仍只记录修复后的 `Sha256` 与 `Size`；卸载/重新计划行为不变（修复后不重复写入、卸载只删 manifest 记录的文件）。修复签名与告警不持久化，随计划/部署结果展示。
- 不修改 `Games/<game>/Mods/` 里的 staging 源文件。

## 5. 官方 Slots Loader 安装与远端批准清单（已取消，不实现）

> 2026-12-18 后续确认：不使用额外服装槽位后，本节全部内容不实现（`config/sf6-loader-pins.json`、`Sf6LoaderPins`/`Sf6LoaderService`、`slotsloader.*` RPC 与设置页卡片均已移除）。以下仅保留为历史设计记录；实际实现的只有 §2–§4 修复管线。

### 5.1 远端批准清单（启动时读取 RRM）

- 新增仓库文件 `config/sf6-loader-pins.json`（随 RRM 仓库发布在 `main`），启动时后台读取：
  `https://raw.githubusercontent.com/0x4b404ec/RRModManager/main/config/sf6-loader-pins.json`
  可用构造参数覆盖 URL 供测试。
- 请求限制：HTTPS、64 KB 响应上限、约 5 秒超时、非阻塞启动；失败只记日志，不打扰用户。
- Schema：
  ```json
  {
    "format": 1,
    "packages": [
      {
        "id": "slots_loader",
        "version": "1.42.0.1",
        "releaseTag": "v1.73.5",
        "provider": "Wael3rd/SF6-ModSuite",
        "asset": "SF6_SlotsLoader_v1.42.0.zip",
        "size": 7195748,
        "sha256": "601308a195d738b943482dd9254cf1820fdc01fd6c8b7d582598ef67666c8cb6",
        "url": "https://github.com/Wael3rd/SF6-ModSuite/releases/download/v1.73.5/SF6_SlotsLoader_v1.42.0.zip"
      }
    ]
  }
  ```
- 校验：`format == 1`；`id == slots_loader` 仅一条；版本为 1..4 段数字；`asset` 仅允许 `[A-Za-z0-9._+-]{1,200}\.zip` 且不含 `..`；`size` 在 1..64 MB；`sha256` 为 64 位十六进制；`url` 必须为 `https://github.com/Wael3rd/SF6-ModSuite/releases/download/...`（禁止其他主机/路径/查询串）。不合法/超时/网络失败 → 沿用上一次有效 pin，否则使用内嵌 pin。
- 内嵌 pin：当前官方 zip `1.42.0.1` / `v1.73.5` / `SF6_SlotsLoader_v1.42.0.zip` / 7,195,748 / `601308a1...66c8cb6`。
- 清单只读 RRM 自己的文件；不使用、不复制 Slotsloader 的 `dependencies.json` 或 slim zip。

### 5.2 安装 / 更新 / 卸载（仅 SF6 可选前置）

新增 `src/RRModManager.Core/Prerequisites/Sf6LoaderPins.cs` 与 `Sf6LoaderService.cs`，独立存储根 `data/slotsloader/<gameKey>/`（避免被 REFramework 的 `CleanupAsync` 清掉）：

```text
data/slotsloader/<gameKey>/
  state.json         版本、sha256、releaseTag、pin来源、安装时间、已安装文件清单(相对路径/sha256/size)、覆盖前备份记录
  install.lock
  downloads/<asset>.zip
  backups/<sha256>
```

- 检测：`reframework/plugins/SF6_CostumeSlotsNative.dll` 存在即视为装有 loader（与 Wael3rd 发布 manifest 的 proof 一致）；有 `state.json` 时显示版本，手动安装无 state 时尝试读取游戏根 `modinfo.ini` 的 `version=`，否则显示“未知版本”。
- 官方 zip 内容（2026-12-18 下载核对，SHA-256 与 pin 一致）：根目录 `amd_ags_x64.dll`（代理）、`amd_ags_x64_real.dll`、`modinfo.ini`、`README.txt`、`SF6_SlotsClean.exe`；`reframework/plugins/SF6_CostumeSlotsNative.dll`、`report_mod.dll`；`reframework/data/SF6_Costumes_Data/...`（静态索引与 `vanilla_costume_index.tsv`）；`reframework/costume_mods/` 的角色空目录 + `LISEZMOI.txt` + 审计脚本；`reframework/costume_mods_nsfw/` 空目录与说明；`reframework/stage_mods|title_mods|ui_mods/README.txt`。官方包本身包含额外槽位相关的目录与说明文件，但 RRM 只负责按包安装，不写入任何 outfit，也不管理槽位。
- 安装：
  1. `GameProcessGuard.EnsureNotRunning`；获取独立文件锁；
  2. 从批准 pin 下载到 `.part`（强制大小上限与增量 SHA-256，长度/SHA 必须匹配，成功后重命名；失败删除 `.part`）；
  3. 用 `ZipArchive` 安全解压官方 zip 到游戏根目录：拒绝绝对路径、`..`、盘符、非法 Windows 名、大小写重复条目，限制条目数与解压总量（512 MB）；目录项不单独落盘，由文件父目录自动创建；
  4. 覆盖任何已存在且不是本工具记录的文件前，按 SHA-256 备份到 `backups/` 并记录（例如游戏原有的 `amd_ags_x64.dll`、根 `modinfo.ini`）；写入用同目录临时文件 + 校验 + 移动；失败回滚本次写入并还原备份；
  5. 成功后写 `state.json`，记录每个安装文件的相对路径/SHA-256/大小（包括 `reframework/costume_mods/` 下的说明/审计脚本，但**不**创建或写入任何角色 outfit）；确认 proof 文件存在。
- 更新：按同一流程覆盖；保留最初的原文件备份记录；旧版本安装但新版本不再包含的文件，仅当当前哈希等于旧记录时才删除。
- 卸载：游戏运行中拒绝；只删除 `state.files` 中当前哈希仍等于记录的文件；哈希不符的保留并报告；恢复 `state` 中记录的原文件备份；清理因此变空的目录，但保留 `natives`、`reframework`、`reframework/plugins`、`reframework/data`、`reframework/costume_mods`、`reframework/costume_mods_nsfw`、`reframework/data/SF6_Costumes_Data`、`dlc` 及任何非空目录（不整目录删除 `costume_mods`，只删 manifest 记录且哈希匹配的官方说明/脚本）；**不碰** 用户 outfit、用户生成的 `SF6_Costumes_Data` 结果/注册表、loader 生成的 patch PAK、mod 库。
- 不实现额外槽位 UI/`costume_mods` 写入/`outfits.json` 展示。

### 5.3 UI / RPC

- 新增 RPC：`slotsloader.status`、`slotsloader.install`、`slotsloader.uninstall`；状态记录包含：`GameKey`、`Supported`、`Installed`、`InstalledVersion`、`ApprovedVersion`、`UpdateAvailable`、`PinSource`（`remote` / `builtin`）、`GameRunning`、`Error`。
- 设置页「前置」区仅对 SF6 增加“SF6 Slots Loader”卡片：显示已装版本、批准版本、pin 来源、游戏是否运行；按钮“安装/更新/卸载”；进度沿用 `OperationProgress`。启动时由 RPC 宿主触发后台 pin 刷新，`slotsloader.status`/`prereq.check` 可在需要时等待刷新完成（带超时）。
- `--self-test` 覆盖新增 RPC 注册与 UI 无报错；不做额外槽位相关界面。

## 6. 规则与文档变更

- `AGENTS.md` 硬性规则第 9 条改为：**不写游戏 `.pak`；允许只读打开基础/DLC PAK 读取参考文件、proof 与当前文件；禁止改写/清零/失效化游戏 PAK**。同时更新 `docs/sf6-development.md` 第 10 行总原则与相关章节。
- 实现完成后更新：`docs/sf6-development.md`（新增修复管线与只读 PAK 层）、`docs/sf6-slotsloader-comparison.md`（差距状态与已实现范围）、`docs/verification.md`（测试数与覆盖）、`docs/README.md`（设计入口）。
- 许可：CMD 布局表/DXGI 单位表/迁移清单来自 MIT 的 Slots Loader 源码，源码注释保留出处与 MIT 声明。

## 7. 测试与验收

新增/扩展测试（全部基于临时夹具，不依赖真实游戏）：

1. **KPKA 读取**：夹具 PAK 覆盖 stored/deflate（raw 与 zlib 头）/zstd 条目、路径哈希向量、DLC 覆盖顺序、零哈希候选、非 v4/features≠0/越界表拒绝；确认只读打开且不写文件。
2. **游戏参考**：夹具基础/DLC PAK 中的参考 CMD 生成 `CurrentCrcs`；参考 CMD 被零哈希替换的 fallback；缺失/损坏 PAK 的 `Unavailable` 与降级提示。
3. **RSZ 迁移**：SCN/USR/PFB 夹具；proof 确认后旧→新；proof 缺失/仍旧值/不匹配时不改写并告警；6 条表逐项覆盖；重复运行无改动。
4. **CMD/2023 布局**：旧 Cloth 夹具 + 参考 CMD 转换后解析回读（字段、引用重映射、fur 块、CRC、长度变化）；allow-list 升级与 stale 告警；无游戏 PAK 时走内置 `Sf6CmdFix` 兜底且现有测试通过。
5. **mip**：错误 pitch 同级 size 的头部修复；偏移/尺寸整体重建；总长度不符时仅告警不改写；多 image 与未知格式边界。
6. **swatch**：旧版 mod + 当前游戏夹具重建颜色；costume 不符/缺 ID/游戏文件不可读时保留并告警；已是当前版时无改动。
7. **部署闭环**：带夹具 PAK 的 SF6 部署覆盖上述文件类型；manifest 记录修复后哈希；再次计划无写入；purge 正常；游戏 PAK 前后哈希不变；非 SF6 游戏不受影响。
8. **mod PAK 内部迁移**：夹具 KPKA v4（stored/deflate/zstd 条目，含 SCN/USR/PFB 旧签名）经迁移后原条目字节不变、追加条目的偏移/大小/压缩位正确、修复文件可重新被读取；proof 未确认不改写；features≠0/越界表/损坏条目原样返回。
9. 回归：`dotnet test` 全量通过；`dotnet build src/RRModManager.App` 与 `RRModManager.exe --self-test` 通过（若 UI 改动）。

真实环境验证（若本机有 SF6 安装）：只读扫描真实 `re_chunk_000.pak`/DLC，核对参考 CMD 当前 `0x9E32F1F4` 签名与 6 条迁移 proof 的确认结果，并使用真实旧 mod 样本（如 Freyna CMD）验证修复后字节；任何验证都不得写游戏原版 PAK。

## 8. 已确认（2026-12-18）

1. mod `.pak` 内部 RSZ 迁移纳入本次排期，对齐 `PakModFixes.UpgradePak`，仅改部署副本。
2. 设计已批准并实现（只读 PAK + §3 修复管线 + 计划/部署集成）。
3. **不安装 Slots Loader**，不做远端批准清单与额外服装槽位（2026-12-18 后续决定；§5 取消）。
