# 使用手册

命令与行为契约。设计动因见 [设计文档](superpowers/specs/2026-12-09-rrmodmanager-design.md)。

## 命令

| 命令 | 作用 |
|---|---|
| `game add <key> --dir <目录> [--name <显示名>] [--mode loose\|pak-mods\|basic] [--managed a,b]` | 注册游戏；`--managed` 是写入白名单，`basic` 模式必填 |
| `game list` | 列出已注册游戏 |
| `import <压缩包\|目录> --game <key> [--name <名称>]` | 解包进 staging 库（zip/7z/rar/tar），自动剥顶层目录 |
| `list [--game <key>]` | 列出库里的 mod，`*` 表示已启用 |
| `enable <modId> \| --all --game <key>` | 启用（追加到末尾） |
| `disable <modId> \| --all --game <key>` | 禁用 |
| `plan --game <key> [--allow-overwrite] [--json]` | 只算不改：写入/删除/还原/备份/冲突/阻塞 |
| `deploy --game <key> [--allow-overwrite] [--dry-run]` | 执行计划 |
| `purge --game <key>` | 按 manifest 删除并还原被覆盖的原文件 |
| `status --game <key> [--json]` | 受管文件总数、缺失、被改动、未完成事务 |
| `recover --game <key>` | 回滚未完成的事务 |

`modId` 支持唯一前缀，例如 `enable hd-alice`。全局选项：`--root <数据目录>`、`--json`。

退出码：`0` 成功 · `1` 失败 · `2` 用法错误 · `3` 需要人工介入（被阻塞、需 `--allow-overwrite`、有未完成事务）。

## 行为约定

- **受管路径白名单**：mod 里落在白名单外的文件（README、截图等）在导入时忽略并提示；部署阶段出现越界路径直接整单拒绝。
- **冲突**：多个 mod 提供同一路径时，靠后启用的胜出，`plan` 列出胜者与败者。
- **收编**：目标位置已有内容完全一致的文件时不重复复制，直接记入 manifest（`plan` 提示）。
- **默认拒绝覆盖**：目标已存在非本工具写入的文件时阻塞；`--allow-overwrite` 才先备份再覆盖，`purge` 时还原原文件。
- **不改过的文件不删**：卸载时磁盘内容与 manifest 记录不符（用户或其它工具改过），该文件保留并报告。
- **空目录**：卸载后空目录保留，无害。
- **崩溃**：任何中断都会留下 `state/<game>/journal.jsonl`，`status` 会提示，`recover` 按日志逆序回滚并恢复旧 manifest。

## 数据目录

```
<root>/config/games/<key>.json        游戏定义（可手改）
<root>/library/<modId>/files/         解包后的 mod 内容
<root>/state/<key>/manifest.json      已部署文件与被覆盖原文件
<root>/state/<key>/selection.json     启用集合（有序）
<root>/state/<key>/journal.jsonl      进行中的事务
<root>/backup/<sha256>                内容寻址的原文件备份
<root>/tmp/                           导入临时区
```

## 中文输出

程序输出 UTF-8。用 Windows Terminal，或在 `cmd` 里先 `chcp 65001`，否则可能显示乱码。
