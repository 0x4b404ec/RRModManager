# RRModManager

RE Engine 系游戏 mod 管理器。Core 只做"文件从哪来、放到哪、怎么撤"，不做游戏加载。

## 技术栈与约束

- .NET 8（`net8.0`），`Nullable enable`，xunit 2.9.2；SDK 10 可编译。
- 唯一三方依赖：**SharpCompress 1.0.0**（MIT，纯托管解压 zip/7z/rar）。不引入 7z.exe/WinRAR 外部进程。
- **不写游戏 `.pak`**（不失效化、不改 TOC、不重写游戏原版基础/DLC PAK）。允许只读打开基础 `re_chunk_000.pak` 与 `dlc/*.pak`，仅用于读取参考 CMD、迁移 proof 与当前色板；松散文件加载由 REFramework 提供。mod patch PAK 副本的 RSZ 签名修复只发生在 RRM 自己部署的输出上。例外边界：RRM 可安装官方 SF6 Slots Loader，由其启动时自行生成 `re_chunk_000.pak.patch_*.pak`；RRM 自身代码不直接写游戏原版/DLC PAK。
- 命令 `rrm`；**内部数据默认放程序目录下的 `data/`**（便携，不写用户目录），玩家可见的 `Games/` 默认与 exe 同级。程序目录不可写时直接报错，提示用 `--root`；不要偷偷回落到 `%LOCALAPPDATA%`。

## 分层

```
Core/
  Paths        路径规范化、白名单判定、越界拦截、长路径
  Io           Fs（长路径 + flush）、Hashing（sha256 / 目录树哈希）
  Archives     压缩包读取、顶层目录判定
  Metadata     modinfo.ini 解析
  Library      staging 库与导入
  Games        游戏定义（JSON 数据）与注册表、内置预设
  Planning     目标映射、冲突裁决、差异计划
  Deployment   manifest、backup、journal、执行与回滚
  State        启用集合、数据目录写锁
  Nexus        v3 API 客户端、凭据（DPAPI）、下载安装编排
  Activities   长操作的进度事件
  Protocol     JSON-RPC 分发器（GUI 桥，可单测）
  Slots        SF6 Slots Loader 安装/状态 + 额外服装槽位合成、写入与卸载
  Application  RrmSession：UI/CLI 共用门面
Cli/           参数解析 + 输出 + 退出码，不含业务判断
App/           WinForms + WebView2 薄宿主，不含业务判断
web/           Vue 3 + Tailwind 4 + shadcn-vue 约定
```

新增游戏只加 JSON，不改代码；新增界面只调 `RrmSession`，不碰 manifest/journal。

## 硬性规则（改代码前先读）

1. **日志先于动作**：`Deployer` 里任何写/删/还原，必须先 `journal.Append(...)` 再执行。违背这条，崩溃回滚就是假的。
2. **写后校验哈希**：复制完算 sha256 对比，防止杀软/同步盘静默篡改。
3. **不删来源不明的文件**：卸载时哈希不符就保留并报告；`recover` 时无法判定的文件移入 `trash/`，不直接删。
4. **路径三重校验**：解包 entry、导入落库、部署目标各校验一次；越界一律拒绝并计入问题。
5. **默认拒绝覆盖**：目标已有非本工具文件 → 阻塞；只有 `--allow-overwrite` 才备份后覆盖。
6. **staging 不可变**：`Games/<game>/Mods/<modId>/files/` 只读语义，重新导入生成新 id。
7. **受管路径两种形态**：目录前缀（`natives`）与单层通配（`*.pak`，不跨 `/`）。新增受管路径必须能被 `PathNormalizer.TryNormalizeManagedPattern` 通过，否则注册时就报错。
8. **凭据不进日志**：Nexus API key 只经 `NexusCredentialStore`（DPAPI）读写，任何命令都不得打印 key、写到异常消息或落进 manifest。
9. **写命令持锁**：任何会改 `manifest/journal/selection/library` 的命令必须先 `DataRootLock.Acquire`；只读命令不加锁。长操作通过 `IProgress<OperationProgress>` 上报，CLI 写 stderr、GUI 走 JSON-RPC，不另造一套进度类型。
10. **宿主不写业务**：`App/` 只做窗口、WebView2 生命周期与 JSON-RPC 转发；所有业务经 `RrmSession`。前端只通过 `RpcClient` 访问数据，禁止直接读写文件。UI 改动必须能通过 `RRModManager.exe --self-test`。

## Fluffy 兼容基线

- SF6 的安装/部署兼容行为直接对齐 Fluffy Mod Manager 最新发布版（截至 2026-12 为 v3.084：包含 v3.057 贴图扩展改写、v3.081 CMD RSZ CRC 修复、v3.084 忽略 `.git` 等）。
- Fluffy 发布新版本后，先读它的 change-log 与实际行为变化，再更新 RRM 规则和内置 RE_RSZ CRC 映射（`Resources/sf6-rsz-crc.gz`）；不要停留在旧版本或自行猜格式。
- 修复能力同时对齐 Slotsloader（只读游戏 PAK 获取参考 CMD/proof；RSZ 签名迁移、2023 CMD 布局、allow-list CRC、TEX mip、swatch、mod patch PAK 内部签名迁移）；同时提供官方 SF6 Slots Loader 安装/更新/卸载与额外服装槽位（写入 `reframework/costume_mods/<Character>/<OutfitName>/`，由 loader 启动时生成 patch PAK）；不复制 `manager/` 源码、不做 Replace original/PAK invalidation/配方混搭/游戏内选项。
- 需要真机/样本验证时，用 `Sf6PaksTests`、`Sf6FixesTests`、`Sf6DeployFixTests`、`Sf6CmdFixTests`、`Sf6TextureRewriteTests`、`SlotsCharacterMapTests`、`SlotsLoaderTests`、`OutfitSlotTests` 和本地真实 SF6 PAK/Mod 做回归。

## 命令

```powershell
dotnet build
dotnet test          # 全部 360 个用例必须通过
dotnet build src/RRModManager.App   # GUI 也要能编译（需要先 npm install）
dotnet run --project src/RRModManager.Cli -- --root .\local-data --help
```

`local-data/` 已在 `.gitignore`，可放心用它做手工验证，不入库。

## 文档

入口 `docs/README.md`；设计文档在 `docs/superpowers/specs/`。
