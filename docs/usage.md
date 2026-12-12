# 使用手册

命令与行为契约。设计动因见 [设计文档](superpowers/specs/2026-12-09-rrmodmanager-design.md)。

## 命令

| 命令 | 作用 |
|---|---|
| `game presets` | 列出内置预设（sf6 / tekken8 / re2 / re3 / re4 / re8 / re9） |
| `game add <key> --dir <目录> [--preset <id>] [--name <显示名>] [--mode ...] [--managed a,b]` | 注册游戏；`--preset` 自动带上模式与受管路径 |
| `game list` | 列出已注册游戏 |
| `import <压缩包\|目录> --game <key> [--name <名称>]` | 解包进当前游戏的 mod 库（zip/7z/rar/tar），自动剥顶层目录 |
| `list [--game <key>]` | 列出库里的 mod，`*` 表示已启用 |
| `enable <modId> \| --all --game <key>` | 启用（追加到末尾）；`--all` 只启用适配该游戏的 mod |
| `disable <modId> \| --all --game <key>` | 禁用 |
| `plan --game <key> [--allow-overwrite] [--json]` | 只算不改：写入/删除/还原/备份/冲突/阻塞 |
| `deploy --game <key> [--allow-overwrite] [--dry-run]` | 执行计划 |
| `purge --game <key>` | 按 manifest 删除并还原被覆盖的原文件 |
| `status --game <key> [--json]` | 受管文件总数、缺失、被改动、未完成事务 |
| `recover --game <key>` | 回滚未完成的事务 |

`modId` 支持唯一前缀，例如 `enable hd-alice`。全局选项：`--root <数据目录>`、`--json`。

退出码：`0` 成功 · `1` 失败 · `2` 用法错误 · `3` 需要人工介入（被阻塞、需 `--allow-overwrite`、有未完成事务） · `10` 有新版本（`update --check`）。

## 程序自身

| 命令 | 作用 |
|---|---|
| `version [--json]` | 版本、提交号、分发形态（selfcontained / frameworkdependent / dev）、更新源 |
| `update --check [--json]` | 只查最新版；有新版本返回 `10` |
| `update [--no-restart]` | 下载 → SHA256 校验 → 替换 exe → 自动重启（`--no-restart` 下次启动生效） |

发布与更新细节（资产命名、校验、失败回滚、手动回退）见 [发布与更新](release.md)。

## Nexus Mods

搜索、下载、导入、启用一条链：`nexus search / files / versions / install`，需要账号 API key（本地 DPAPI 加密）。

```powershell
rrm nexus key <api-key>
rrm nexus search re4 "Ada"
rrm nexus install re4 <modId>
```

完整用法、Premium 与免费下载键的差别、失败语义见 [Nexus Mods 集成](nexus.md)。

## 内置预设

```powershell
rrm game presets
rrm game add sf6 --dir "D:\Steam\steamapps\common\Street Fighter 6" --preset sf6
```

| 预设 | 部署模式 | 受管路径 | 备注 |
|---|---|---|---|
| `silksong` | plugins | `BepInEx`, `plugins` | Unity/BepInEx 5；根 DLL 与 `plugins/` 映射到 `BepInEx/plugins`，先在前置组件安装 BepInEx |
| `sf6` | pak | `natives`, `reframework`, `*.pak` | pak 放游戏根目录；`natives` 类 mod 需要 REFramework nightly，并在 `re2_fw_config.txt` 开启 `LooseFileLoader_Enabled`；旧 `.tex.143230113` 自动改写为 `.tex.241101895` |
| `tekken8` | pak | `Polaris/Content/Paks/Mods`, `.../~mods` | `.pak/.ucas/.utoc` 需同目录 |
| `re2` `re3` `re4` `re8` | loose | `natives`, `reframework`, `dinput8.dll` | 需要 REFramework |
| `re9` | pak | `pak_mods`, `reframework` | 2024+ 引擎封了 `natives` |

别名可用：`tk8`、`re4r`、`village`、`requiem` 等。显式 `--mode` / `--managed` 会覆盖预设；只覆盖 `--mode` 时受管路径回落到该模式的默认值。预设路径来自社区 mod 安装指南，尚未实机验证。

## 行为约定

- **受管路径白名单**：mod 里落在白名单外的文件（README、截图等）在导入时忽略并提示；部署阶段出现越界路径直接整单拒绝。
- **冲突**：多个 mod 提供同一路径时，靠后启用的胜出，`plan` 列出胜者与败者。
- **收编**：目标位置已有内容完全一致的文件时不重复复制，直接记入 manifest（`plan` 提示）。
- **默认拒绝覆盖**：目标已存在非本工具写入的文件时阻塞；`--allow-overwrite` 才先备份再覆盖，`purge` 时还原原文件。
- **不改过的文件不删**：卸载时磁盘内容与 manifest 记录不符（用户或其它工具改过），该文件保留并报告。
- **空目录**：卸载后空目录保留，无害。
- **崩溃**：任何中断都会留下 `state/<game>/journal.jsonl`，`status` 会提示，`recover` 按日志逆序回滚并恢复旧 manifest。
- **并发**：写命令（注册/导入/启用/部署/卸载/回滚/Nexus 安装/更新）会独占数据目录；另一个进程正在写时，写命令返回退出码 `3` 并提示关闭对方，只读命令（`list`/`plan`/`status`/`nexus search`）不受影响。
- **进度**：导入、部署、卸载、Nexus 下载会往 **stderr** 打 `[deploy/write] 12/34 path` 这样的进度行；stdout 只放结果与 `--json`。

## 数据目录

**内部数据放在程序目录下的 `data/`**（便携，不写 `%LOCALAPPDATA%`）。玩家可见的 `Games/` 默认与 `RRModManager.exe` 同级，方便直接查看 mod 与下载包；用 `--root <目录>` 时改为 `<目录>/Games`。程序目录不可写时直接报错，不会偷偷落到用户目录。

```
<exe>/Games/<key>/Mods/                压缩包直接放这里；目录来源的 mod 用 <modId>/files/
<exe>/Games/<key>/mods.json           该游戏的共享元数据索引（不再为每个 mod 建 meta.json）
<data>/config/games/<key>.json          游戏定义（可手改）
<data>/state/<key>/manifest.json        已部署文件与被覆盖原文件
<data>/state/<key>/selection.json       启用集合（有序）
<data>/state/<key>/journal.jsonl        进行中的事务
<data>/backup/<sha256>                  内容寻址的原文件备份
<data>/tmp/                             导入临时区
```

每个游戏的 mod 与压缩包相互独立；切换游戏只读写对应的 `Games/<key>/`。旧版全局 `library/`、`<data>/Games/`、旧 `Downloads/` 与每个 mod 的 `meta.json` 会在启动时迁移，迁空后删除。

## 中文输出

程序输出 UTF-8。用 Windows Terminal，或在 `cmd` 里先 `chcp 65001`，否则可能显示乱码。
