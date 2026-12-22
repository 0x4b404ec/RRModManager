# SF6 Slots Loader 额外服装槽位 Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:test-driven-development. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 在 RRM 中接入 SF6 Slots Loader 的安装/管理与额外服装槽位的安装/卸载/状态展示。

**Architecture:** `Core/Slots/` 独立实现角色映射、Loader 安装服务、槽位合成/安装/卸载服务与状态读取；`RrmRpcService` 暴露 `slots.*` RPC，长任务走 `JobRunner`；Vue 设置页与 MOD 库接入；所有写操作检查游戏运行中与路径越界，不写游戏原版 PAK，不改写 loader 数据文件。

**Tech Stack:** .NET 8 / xUnit / SharpCompress / System.Text.Json；Vue 3 + TypeScript + Tailwind。

**Spec:** [2026-12-22 SF6 Slots Loader 集成设计](../specs/2026-12-22-sf6-slots-loader-integration.md)

## Global Constraints

- 唯一三方依赖保持 SharpCompress 1.0.0；不新增 NuGet/npm 依赖。
- 不写游戏原版/DLC `.pak`；允许已安装的 Slots Loader 启动时自行生成 patch PAK。
- 不复制 `manager/` 源码；只使用官方 Slots Loader zip 与公开契约。
- 所有写操作前检查 `GameProcessGuard.EnsureNotRunning(game)` 与路径合法性；游戏运行中拒绝。
- 写入槽位前运行现有 `Sf6FixPipeline`；写后校验 SHA-256。
- 绝不删除用户 `costume_mods` / `costume_mods_nsfw` / `SF6_Costumes_Data` 数据或 `outfits.json`/`registry.json`。

## Review Focus

- 同名 DLL/插件冲突或外部修改后的文件处理：不静默覆盖或删除用户文件。
- 多角色 mod 或纯 `.pak` mod 不应错误写入槽位。
- `outfits.json` 缺失/损坏/过期时不应误报 loaded。
- 游戏运行中或并发安装时应安全拒绝。
- 更新槽位失败后旧槽位目录与状态应可恢复。

---

### Task 1: 角色映射与模型

**Files:** Create `src/RRModManager.Core/Slots/SlotsCharacterMap.cs`, `src/RRModManager.Core/Slots/SlotsModels.cs`; Test `tests/RRModManager.Core.Tests/SlotsCharacterMapTests.cs`.

- [ ] 写失败测试：所有 `esfNNN` 映射、`TryExtractEsf`、多角色/未知码、esf000 中性。
- [ ] 运行测试确认失败。
- [ ] 实现映射表、路径提取、模型记录。
- [ ] 运行测试通过。

### Task 2: Loader 下载、安装、冲突、卸载

**Files:** Create `src/RRModManager.Core/Slots/MirrorAssetDownloader.cs`, `src/RRModManager.Core/Slots/SlotsLoaderService.cs`; Test `tests/RRModManager.Core.Tests/SlotsLoaderTests.cs`.

- [ ] 写失败测试：本地 zip 安装与哈希校验、缺 REFramework、冲突返回/确认后备份覆盖、卸载保留修改/用户文件、游戏运行中拒绝、镜像回退下载。
- [ ] 实现 pinned 包信息、下载回退、清单/状态、冲突确认、备份、卸载安全。
- [ ] 运行测试通过。

### Task 3: 槽位合成、安装、卸载与状态

**Files:** Create `src/RRModManager.Core/Slots/OutfitSlotService.cs`; Test `tests/RRModManager.Core.Tests/OutfitSlotTests.cs`.

- [ ] 写失败测试：单 mod/合集合成覆盖顺序、角色识别/多角色分支、纯 pak 拒绝、贴图扩展改写、SF6 管線调用、同名 RRM 更新/非 RRM 拒绝、外部修改拒绝卸载、状态读取 loaded/pending/notInLast/modified、普通启用状态不变、loader 未安装/游戏运行中拒绝。
- [ ] 实现 `Inspect` / `Install` / `Uninstall` / `Status`。
- [ ] 运行测试通过。

### Task 4: RPC 与 JobRunner

**Files:** Modify `src/RRModManager.Core/Protocol/RrmRpcService.cs`, `src/RRModManager.App/JobRunner.cs`; Test `tests/RRModManager.Core.Tests/ProtocolTests.cs` 或新测试.

- [ ] 写失败测试：`slots.status`/`slots.inspect` 等 RPC 返回结构。
- [ ] 接入 `SlotsLoaderService`/`OutfitSlotService`、RPC handlers 与 JobRunner 白名单。
- [ ] 运行测试通过。

### Task 5: 前端设置页与 MOD 库

**Files:** Modify `web/src/types.ts`, `web/src/rpc.ts`, `web/src/views/SettingsView.vue`, `web/src/views/ModsView.vue`, `web/src/App.vue`（若需 presetId）; docs `docs/ui.md`.

- [ ] 设置页「SF6 Slots Loader」卡片：状态、安装/更新、本地 zip、卸载、冲突与 REFramework 引导。
- [ ] MOD 库：工具栏「服装槽位」管理弹窗、详情栏「安装为服装槽位」、安装弹窗（角色/名称/更新确认/loader 引导）、详情区槽位计数与快捷卸载。
- [ ] MockRpc 增加 slots 方法便于浏览器验证。
- [ ] `npm run build` 通过。

### Task 6: 文档与验证

**Files:** Modify `AGENTS.md`, `docs/release.md`/`docs/ui.md`/`docs/verification.md`/`CHANGELOG.md`（如需）, 设计文档状态。

- [ ] 更新测试数量与覆盖说明、PAK 边界说明、UI/发布文档。
- [ ] 运行全量 `dotnet test`、`npm run build`、Release 构建与 `--self-test`。
- [ ] 清理验证临时文件；不要提交除非用户要求。
