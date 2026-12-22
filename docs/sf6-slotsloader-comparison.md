# RRM 与 Slotsloader Manager 对比及最小集成方案

- 日期：2026-12-18
- 研究对象：[ZZtaii/slotsloader-manager](https://github.com/ZZtaii/slotsloader-manager)
- 当前上游快照：Slots Loader `1.42.0.1` / SF6 Mod Suite release `v1.73.5`（见其 `dependencies.json`）
- 本文是**对比与方案文档**；2026-12-18 的已确认范围已按 [SF6 修复对齐设计](superpowers/specs/2026-12-18-sf6-fixes-alignment.md) 实现（只读游戏 PAK、RSZ/CMD/布局/mip/swatch/mod PAK 修复）。
- 2026-12-22 更新：已重新确认接入**官方 SF6 Slots Loader 管理与额外服装槽位最小闭环**（不安装远端动态 pin、不做 Replace original/PAK invalidation/配方混搭/游戏内选项），实现设计见 [2026-12-22 SF6 Slots Loader 集成设计](superpowers/specs/2026-12-22-sf6-slots-loader-integration.md)。

## 0. 结论摘要

用户确认的边界：

| 决定 | 选择 |
|---|---|
| 目标 | 对齐 Slotsloader Manager 的 **SF6 修复能力**（2026-12-18 更新） |
| 游戏 PAK | **允许只读**基础/DLC PAK（参考 CMD、迁移 proof、当前色板）；仍禁止写入/失效化游戏 PAK |
| 修复范围 | RSZ 签名迁移 + CMD CRC + 2023 CMD 布局 + 贴图 mip 表 + swatch，全部排期与 Slotsloader 对齐 |
| Loader 安装 | **不安装** Slots Loader、不读取远端批准清单（2026-12-18 后续决定）；只对齐其修复行为 |
| 额外槽位 | **不接入**：不做 `costume_mods` / 槽位 UI / Replace original / PAK 替换 / 配方与助手 |
| 许可 | RRM 按公开发布处理：不复制 `manager/` 代码；Loader/MIT 部分可参考并保留许可 |
| 实现设计 | 见 [`docs/superpowers/specs/2026-12-18-sf6-fixes-alignment.md`](superpowers/specs/2026-12-18-sf6-fixes-alignment.md) |

一句话理解：

> 它把「额外服装槽位」交给一个 C++ REFramework 插件（SF6 Slots Loader），Manager 负责把 mod 组合成 `reframework/costume_mods/<角色>/<服装>/` 目录，并额外提供一套独立的「覆盖原服装」引擎（loose 或 PAK hash 失效）和面向 SF6 版本更新的一揽子修复器。

## 1. 仓库组成

| 部分 | 语言/技术 | 作用 |
|---|---|---|
| `manager/`（Slotsloader Manager） | C# 5 / .NET Framework 4.8 / WinForms | 专用 SF6 mod 管理器：库检索、选项组合、安装额外槽位、覆盖原服装、预设、迁移、修复、更新、助手 |
| `costumes/`、`common/`、`plugin/`、`proxy/`、`stages/`、`updater/` 等 | C++ | SF6 Slots Loader / SF6 Mod Suite 源码的同步副本；由 REFramework 加载，负责槽位分配与资源修复 |
| `.github/workflows/sync-suite.yml`、`sync_suite.py` | Python/GitHub Actions | 每 30 分钟从 Wael3rd 的 SF6 Mod Suite（源码在私有仓库）同步 loader 源码和 release，自动开 PR 更新 `dependencies.json` |
| `dependencies.json` | JSON | 批准分发的 loader/native core 版本、文件名、大小、SHA-256；Manager 安装前校验 |
| `docs/`、`manager/docs/` | Markdown | 契约、架构、UI、维护说明 |

### 1.1 当前批准版本（`dependencies.json`）

| 包 | 版本 | 文件 | 大小 | SHA-256 |
|---|---|---|---:|---|
| SF6 Slots Loader（官方完整 zip） | `1.42.0.1` | `SF6_SlotsLoader_v1.42.0.zip` | 7,195,748 | `601308a195d738b943482dd9254cf1820fdc01fd6c8b7d582598ef67666c8cb6` |
| Slots Loader slim（本仓库预发布） | `1.42.0.1` | `SF6_SlotsLoader_v1.42.0.1-fixes-manager.zip` | 4,556,484 | `119e28d54aa84e079b7c3404d0984f96109a242fb387e1651d2f7c72446fe61b` |
| SF6 Native Core | `0.9.75` | `SF6_NativeCore_0.9.75.zip` | 1,127,554 | `ae06f7a26fa17718d78340018c8eb570b42e3d9b93838857ab61eadd8c883635` |

说明：

- 官方完整 zip 来自 `Wael3rd/SF6-ModSuite` release；
- slim zip 是 Slotsloader Manager 自己从官方完整 zip 裁剪并发布的预发布资产，去掉 `SF6_SlotsClean.exe`、封面图、Report a bug、审计脚本、标题图等；
- Manager 1.0.21+ 优先使用 slim zip，旧版使用官方完整 zip；
- 用户选择 **A：直接使用官方 Wael3rd zip，并由 RRM 自己维护 SHA-256 固定列表**，不复制 Manager 的 slim 裁剪逻辑。

### 1.2 许可结论（重要）

- **Loader 源码**（除 `manager/` 外的部分）：MIT（Wael3rd/ZZtaii），可参考/再分发，保留版权与许可声明。
- **`manager/` 源码**：`Source-Available Personal Use License`，Copyright (c) 2026 ZZtai：
  - 允许个人、非商业查看/修改/运行；
  - **不允许未经书面许可再分发源码或编译产物、打包、销售、商业使用**。
- 因此 RRM（按公开发布处理）：
  - 不复制/改写 `manager/` 的 C# 源码或资源；
  - 可以独立实现相同行为，依据公开文档、loader 契约和可观察行为；
  - 可集成/参考 MIT 的 loader 源码或直接安装官方 loader zip，并保留 `THIRD_PARTY` 声明。

## 2. Slotsloader Manager 的核心机制

### 2.1 额外服装槽位（Extra outfits）

- 安装目录固定为：

```text
<SF6>/reframework/costume_mods/<Character>/<Outfit name>/
  modinfo.ini
  .slots-installer.json     (Manager 自己的安装归属清单)
  natives/stm/...
```

- Manager 负责把一个 mod 的选中选项展开/合成为一份完整文件集，再用 SHA-256 记录 provenance；
- 安装过程有 staging / backup / disabled / trash 等同级目录，备份不放在 `costume_mods` 内（否则会被 loader 当成另一个 mod 源）；
- 真正的额外槽位分配在 **下一次游戏启动** 时由 Slots Loader 完成；
- 每个角色最多 100 个额外槽位（内部 ID 5..104）；
- 槽位可用性取决于玩家拥有哪些原服装（Outfit 2/3/4 未拥有则不显示）；
- 结果写到：

```text
<SF6>/reframework/data/SF6_Costumes_Data/outfits.json
```

Manager 用 `outfits.json` 和安装路径精确匹配来展示“已加载/待重启/未在结果中”等状态；这只是上次 loader 运行结果，不等于实时渲染验证。

### 2.2 Loader 与 Manager 的契约

- `reframework/data/SF6_Costumes_Data/manager_installs.json`：Manager 写出的已管理替换文件清单，让其他 costume loader 不去动 Managed 文件；
- `manager_parts.json` + `manager_parts/`：加载器“游戏内选项”模式下，把附加部件作为游戏内选项读取的契约；
- `variants.json` / `variant_choices.json`：预览/选择某个 drop-in mod 的变体开关；
- `LoaderFlags` 负责同步这些状态；只有在特定条件（如 loader 版本/开关开启）下才写对应文件。

### 2.3 Replace original（覆盖原服装，已知但本次不做）

Manager 2.0+ 还有独立的覆盖引擎，两种方法：

- **Loose**：写 `natives`，要求 REFramework 和 `LooseFileLoader_Enabled=true`；默认在检测到 REF 时使用；
- **PAK**：对每个 `natives/...` 路径，在基础 PAK 和 DLC PAK 的 entry table 中找到匹配路径哈希的行，把该行的两个哈希字段清零（条目起始 `16 + index * 48`，8 字节），并记录原始值用于还原；
- 修改前保存 PAK 头和原始表到 `Data/pak-backups`，写后校验；
- patch PAK（如 `re_chunk_000.pak.patch_*.pak`）永不修改，遇到时 PAK 方法报错；
- `ReplaceEngine` 维护 `replace-state.json`、`replace-store`、journal，支持启用/停用/优先级/恢复。

这与 RRM 的边界直接冲突：RRM 目前**不读取也不写入游戏 `.pak`**，只做松散文件和 patch PAK 重命名。因此按 Q3 A 的结论，Replace original/PAK invalidation **不纳入本次最小方案**，仅作为参考记录。

### 2.4 Fluffy 互通（参考）

- Manager 只读 Fluffy 的 `Games/SF6/installed.ini`，不反写；
- 支持从 Fluffy 迁移已安装 mod 到 Manager replacements；
- 卸载 Fluffy mod 时按 Fluffy 自己的 `Log.txt` 语义恢复备份/共享文件，并保留本 Manager 接管的文件；
- 这部分对 RRM 的意义是“兼容边界参考”，不是本次要做的事。

## 3. SF6 修复能力对比

Slotsloader Manager 的修复比 RRM 当前实现更深，且大量以**游戏自身文件为事实来源**，而不是只依赖外部 JSON。

| 修复 | Slotsloader Manager 做法 | RRM 当前状态 | 对齐建议 |
|---|---|---|---|
| 贴图后缀升级 | 读游戏当前 tex 版本，升级旧 `143230113` 等后缀 | 已做：目标路径 `.tex.143230113` → `.tex.241101895` | 保留，按新游戏版本更新后缀表 |
| CMD 结构 CRC（`0x9E32F1F4`） | 从游戏 PAK 读取**当前版本的参考 CMD**（`esf001_001_cmd_000.user.2`），取其当前 CRC；对 allow-list 类型更新旧 CRC | 已实现：有参考 CMD 时用 allow-list `0x9E32F1F4` + 游戏当前 CRC（`Sf6ColourFix`）；无参考时保留内置 `rszsf6` 映射的 Fluffy v3.081 兜底 | 已对齐；游戏 PAK 不可用时降级并提示 |
| 2023 版 CMD 布局转换 | 解析旧 CMD 的 `app.CostumeMaterialData.Cloth` 布局，从游戏参考 CMD 复制 `ShellFurColor` 及 5 个值，重写为当前布局并更新 CRC | 已实现：`Sf6ColourFix.TryUpgradeLayout`（依赖参考 CMD；不可用则跳过并保留旧文件） | 已对齐 |
| 贴图 mip 表修复 | 检查并修复 mip 表 row pitch（内嵌在 Manager `ModFixes`，loader 侧也有同类逻辑） | 已实现：`Sf6TextureFix`（pitch 头部修复 + 总长度匹配时重排偏移/尺寸；不可修则告警） | 已对齐 |
| Swatch CRC | 旧 `0x02CC614B` → 当前 `0x30F82F2F`，且要求游戏里有对应 swatch 且行结构匹配才转换 | 已实现：`Sf6SwatchFix` 读游戏当前同路径文件重建，只复制 mod 的颜色 ID | 已对齐 |
| RSZ 类型签名迁移（scene/user/prefab） | `common/crc_migrations.hpp` / `PakModFixes.cs`：6 条迁移（含 2026-12-17 的 5 条 + 更早 stage 1 条），只把 `old` 改成 `current`，且必须由游戏 proof 文件确认当前签名；支持 loose 文件和 mod 内 PAK，未确认的保留并提示 | 已实现：`Sf6Migrations` + `Sf6GameData`（proof 确认）；覆盖 `.scn.20` / `.pfb.17` / `.user.2` | 已对齐 |
| mod PAK 内部修复 | 只对 KPKA v4、无 features 的 mod `.pak` 解压目标 entry、修改后以 raw deflate 追加并改表 | 已实现签名迁移部分：`Sf6ModPakFix` 只改 RRM 部署的 mod patch PAK 副本；不做其他 PAK 改写 | 已对齐（不写游戏原版 PAK） |
| 文件/图片/`.git` 忽略 | 导入与打包时跳过无关文件 | 已做：RootDetector 忽略 `.git`/`.vs`/`.git*`、metadata/图片 | 保持 |
| 运行中/外部工具保护 | 检查 SF6 运行、外部 manager 运行、外部改动检测 | 已做部分：游戏运行中拒绝写 | 按 RRM 现状继续 |

### 3.1 2026-12-17 游戏更新的 5 条 RSZ 迁移

来自 `common/crc_migrations.hpp` / `PakModFixes.cs`（Steam build 26450656）：

| Type ID | 类型名 | 旧 CRC | 新 CRC |
|---|---|---|---|
| `0x3F832FE5` | `app.battle.assets.FighterVisualHolder.SettingData` | `0x893E9FE8` | `0xCC9959AF` |
| `0xC413D9AC` | `app.battle.assets.PartsContainer` | `0xCABE6DEF` | `0x5F13DAA9` |
| `0x7B5E12C1` | `app.PlayerBehavior` | `0x78DAECB8` | `0xBE765A4D` |
| `0x833D12F9` | `app.worldtour.WTNpcVisualAttachedData` | `0xE0F1B24B` | `0xE1F72E6E` |
| `0x019A4058` | `app.worldtour.WTAttachmentController` | `0x6ABFC452` | `0x41AB49E4` |

另有一条更早的 stage 迁移（Aokigahara，2026-06）：

| Type ID | 类型名 | 旧 CRC | 新 CRC |
|---|---|---|---|
| `0x6F2DDD5A` | `app.worldtour.om.WTCityOMSetter` | `0x2282AF4F` | `0x630E72C4` |

关键限制：这些迁移**只改旧的已知 CRC 到新 CRC**，不改字段布局；且 Slotsloader Manager 只有在游戏 PAK 中命中 proof 文件并确认当前签名时才应用，避免把不匹配的 mod 改坏。

## 4. RRM 的差距与关键设计冲突

### 4.1 RRM 已有

- SF6 预设、受管路径、PAK patch 重命名；
- REFramework（SF6 专用 `SF6.zip`）+ LooseFileLoader 自动配置/清理；
- 贴图扩展改写；
- CMD `*_cmd*.user.2` 的 RSZ CRC 修复（内置 RE_RSZ 映射，`Sf6CmdFix`）；
- 导入垃圾文件忽略、预览、事务/恢复/运行保护。

### 4.2 主要差距

1. **没有从游戏读取事实来源**：RRM 不读 PAK，无法像 Manager 那样读取当前参考 CMD 或 proof 文件；内置 `rszsf6.json` 一旦落后于游戏补丁就会失效。这是 RRM 当前 `AGENTS.md` 硬规则“不读写游戏 `.pak`”与“完全对齐修复能力”的直接冲突。
2. **修复覆盖面窄**：只处理 CMD 的 instance/userdata CRC，不处理 `.scn`/`.pfb`/其他 `.user.2` 的 RSZ 签名迁移，也没有 2023 布局、mip、swatch 修复。
3. **没有额外服装槽位链路**：没有 loader 安装、角色识别/选项组合到 `costume_mods`、`outfits.json` 结果读取。
4. **没有 PAK 失效/PAK 内修复**（按当前边界明确不做）。

### 4.3 需要决定的关键问题：是否允许只读游戏 PAK

若坚持“不读写游戏 `.pak`”：

- 只能继续随 RRM 发版更新 `rszsf6` 映射/迁移表，无法在运行时从游戏当前版本推导 CRC，也无法做 proof 校验；
- 游戏小更新后可能需要等 RRM 新版本；
- 不能做 2023 CMD 布局转换（它依赖参考 CMD）。

若允许**只读**游戏 `.pak`（不写）：

- 可复刻 Manager 的参考 CMD 读取、proof 校验与 CRC 迁移确认；
- 需要 KPKA v4 表解析 + zstd/deflate 解压只读实现（目前 RRM 无此依赖）；
- 需修订 `AGENTS.md` 的“不读写游戏 `.pak`”为“不写游戏 `.pak`，只读可用于版本校验/参考文件”；
- 这是架构级决策，先记录，不在本方案擅自改动。

## 5. 许可边界与可借鉴点

| 来源 | 许可 | 可做 | 不可做 |
|---|---|---|---|
| `manager/` 源码、资源 | Source-Available Personal Use | 阅读学习、个人非商业修改 | 复制进公开分发的 RRM、再分发、商业使用 |
| Slots Loader 源码（`common/`、`costumes/` 等） | MIT | 参考、集成、修改、再分发（保留版权/许可） | 移除版权声明 |
| 官方 Slots Loader zip | 随附第三方许可（见 `THIRD_PARTY.md`） | 下载、校验、安装 | 移除随附许可/声明 |
| 设计/契约文档 | 文档内容可参考 | 理解接口、独立实现 | 直接大段复制 Manager 代码或资源 |

RRM 应遵守：

- 只从 MIT 的 loader 源码/公开契约理解格式，不复制 Manager C# 实现；
- 如参考 Loader 源码，记录来源与许可；
- 新实现保持 RRM 的风格与测试，不复刻 Manager UI/功能。

## 6. 最小集成方案（按阶段）

按用户选择：**先修复能力对齐 + 额外槽位；不做 Replace original / PAK 写入**。

### 阶段 0：文档与决策（本文）

- 固化范围、许可边界、差距；
- 公开问题：是否允许只读游戏 PAK（§4.3）；本次先按保守方案列出两个变体。

### 阶段 1：SF6 修复对齐（优先）

1. **更新内置 CRC 映射**：
   - 以当前 RE_RSZ `rszsf6.json` / 游戏参考 CMD 校验更新 `sf6-rsz-crc.gz`；
   - 增加映射版本说明与更新流程测试。
2. **RSZ 签名迁移（`.scn` / `.pfb` / 其他 `.user`）**：
   - 在 `Sf6CmdFix` 之外新增 RSZ container 解析器（需支持 USER/SCN/PFB 的实例表定位，参照公开 RE_RSZ/loader 文档独立实现）；
   - 加入上表 6 条迁移，仅当文件命中旧 CRC 时改为新 CRC；
   - 若允许只读 PAK，则按 Manager 方式先用游戏 proof 文件确认；否则使用内置已验证表并在计划 notes 中提示“基于内置版本表”。
   - 目标：不破坏现有 `Sf6CmdFixTests`，新增 scene/prefab/user 迁移测试与真实 2026-12-17 测试样本。
3. **可选修复**（按收益/风险排序）：
   - 贴图 mip 表 row pitch 检查/修复；
   - 2023 CMD 布局转换（依赖参考 CMD 读取）；
   - Swatch CRC 转换（依赖游戏 swatch 校验）。
4. 明确不做：PAK 写入、PAK invalidation、mod PAK 内 entry 重写。

### 阶段 2：官方 Slots Loader 安装（只装 loader，不做槽位 UI）

1. RRM 维护自己的批准 loader pin（version/file/size/sha256/source release），不复制 Manager 的 `dependencies.json` 逻辑；
2. 下载官方 zip（HTTPS、大小上限、`.part`、校验 size+SHA256）或用户提供本地 zip；
3. 安装到游戏根目录，记录 RRM 自己的安装清单/版本到 `data/`（不要依赖 Manager 的 `.slots-installer.json` 语义）；
4. 卸载/更新时只清理 loader 自己的文件，保留：
   - `reframework/costume_mods/`（用户 outfits）；
   - `reframework/data/SF6_Costumes_Data/`（loader 结果/设置）；
5. 游戏运行中拒绝写入；需要 REFramework 兼容检查；UI 在设置/前置区显示 loader 状态。

### 阶段 3：额外服装槽位（最小闭环）

1. **角色识别**：从 mod 内路径提取 `esfNNN`（沿用 Manager 的公开规则，仅作校验/命名，不从文件名乱猜）；
2. **选项合成**：
   - 复用 RRM 现有 Fluffy 选项树（AddonFor/Dummymod）让用户选择 Main files + 选项；
   - 按 RRM 现有冲突/覆盖规则（同 bundle 选项按启用顺序覆盖）展开成单一文件集；
3. **部署位置**：

```text
<SF6>/reframework/costume_mods/<Character>/<OutfitName>/natives/...
<SF6>/reframework/costume_mods/<Character>/<OutfitName>/modinfo.ini
```

   - 不把备份/staging 放进 `costume_mods`；
   - 校验所有 native 路径属于目标角色，拒绝越界/跨角色；
   - 生成平坦的 `modinfo.ini`（不复用 AddonFor 链）；
   - 需要提供“服装名”输入/建议名；
4. **状态/撤销**：
   - 用 RRM manifest/journal 记录已安装 outfit（或单独 state 文件），支持关闭/删除/恢复；
   - 从 `reframework/data/SF6_Costumes_Data/outfits.json` 只读展示上次 loader 结果（Loaded/Pending/未找到）；
   - 游戏运行中禁止修改；重启游戏后生效；
5. **不做**：Replace original、PAK 替换、配方/混搭、游戏内选项（manager_parts）、助手、继承 Fluffy 安装记录修改。

### 阶段 4：后续可选

- 游戏更新后 `Reapply all`（重新部署 RRM 管理的 mod）；
- 读取 Fluffy 预设/已安装列表做迁移（只读）；
- 多槽位/多名称管理；
- 自定义 loader 更新通道。

## 7. 验收标准（草案）

- 修复对齐：
  - 现有 `Sf6CmdFixTests` 全通过；
  - 新增 2026-12-17 5 条 + Aokigahara 1 条迁移测试；
  - 真实旧版 CMD/SCN/PFB/USER 样本修复后部署，manifest 哈希一致、重复部署 no-op、卸载恢复；
  - 不破坏非 SF6 游戏。
- Loader 安装：
  - 官方 zip 校验通过才安装；坏包/哈希不符拒绝；
  - 安装/卸载不删 `costume_mods` 里的用户 outfits；
  - 运行中拒绝；
- 额外槽位：
  - 选中 Fluffy 组合可生成 `costume_mods/<Character>/<Outfit>/`，重启游戏后 `outfits.json` 出现对应槽位；
  - 卸载后目录清理，不影响其他 outfit；
  - 跨角色/路径越界被拒绝。

## 8. 已确认（2026-12-18 更新）

1. 允许 RRM **只读**游戏基础/DLC `.pak` 获取参考 CMD、proof 与当前色板；不写游戏 PAK。
2. RSZ 签名迁移/CRC 优先，并**同时排期** 2023 CMD 布局、贴图 mip 表、swatch 修复，与 Slotsloader 对齐。
3. **不接入额外服装槽位**；阶段 3（`costume_mods` / 槽位 UI）取消。
4. **不安装 Slots Loader**、不做远端 pin 清单（2026-12-18 后续决定）；修复管线独立于 loader，不创建/管理 `costume_mods` 槽位。

详细实现方案、文件划分与测试/验收见 [2026-12-18 SF6 修复对齐设计](superpowers/specs/2026-12-18-sf6-fixes-alignment.md)。
