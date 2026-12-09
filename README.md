# RRModManager

给 RE Engine 系游戏（RE2/3/4 Remake、RE8、DMC5、MH Rise、SF6 等）用的 mod 管理器。**只复制文件并记账，不改写游戏 `.pak`**；松散文件加载交给 REFramework。

M1 阶段只有 CLI（`rrm`），GUI 与 profile 在 M2/M3。

> 设计依据：`docs/superpowers/specs/2026-12-09-rrmodmanager-design.md`

## 为什么不用 Fluffy

Fluffy Manager 5000 在旧版 RE Engine 上会改写游戏原 `.pak` 让条目失效，副作用是游戏一更新 mod 全失效；它的"备份"还可能备份到别的 mod 上，卸载回不到原版；也没有 profile。本项目：

- 部署前把每个目标文件的 `sha256 + 来源 mod` 记进 manifest，卸载只删自己写过且内容未变的文件；
- 目标位置已有**非本工具**写入的文件时默认拒绝部署，`--allow-overwrite` 才先备份再覆盖；
- 所有动作走事务日志，崩溃后 `rrm recover` 回滚，不留半截状态。

## 快速开始

```powershell
dotnet build
dotnet run --project src/RRModManager.Cli -- --root D:\rrm-data game add re4 --dir "D:\Steam\steamapps\common\RESIDENT EVIL 4  BIOHAZARD RE4"
dotnet run --project src/RRModManager.Cli -- --root D:\rrm-data import "D:\Downloads\HD Alice.zip" --game re4
dotnet run --project src/RRModManager.Cli -- --root D:\rrm-data enable hd-alice --game re4
dotnet run --project src/RRModManager.Cli -- --root D:\rrm-data plan   --game re4      # 先看影响面
dotnet run --project src/RRModManager.Cli -- --root D:\rrm-data deploy --game re4
dotnet run --project src/RRModManager.Cli -- --root D:\rrm-data purge  --game re4      # 回到原版
```

也可以直接跑编译产物 `src/RRModManager.Cli/bin/Debug/net8.0/rrm.exe`。

数据默认放在 `%LOCALAPPDATA%\RRModManager`，用 `--root` 可改到任意目录（便于便携/测试）。

## 命令

| 命令 | 作用 |
|---|---|
| `game add <key> --dir <目录> [--mode loose\|pak-mods\|basic] [--managed a,b]` | 注册游戏；受管路径是写入白名单 |
| `game list` | 列出已注册游戏 |
| `import <压缩包\|目录> --game <key>` | 解包进 staging 库（zip/7z/rar/tar 等），自动剥顶层目录 |
| `list [--game <key>]` | 列出库里的 mod，`*` 表示已启用 |
| `enable/disable <modId>\|--all --game <key>` | 维护启用集合（顺序即加载顺序，靠后者覆盖前者） |
| `plan --game <key>` | 只算不改：写入/删除/还原/备份/冲突/阻塞 |
| `deploy [--dry-run] [--allow-overwrite]` | 执行计划 |
| `purge --game <key>` | 按 manifest 删除并还原被覆盖的原文件 |
| `status [--json]` | 受管文件总数、缺失、被改动、未完成事务 |
| `recover --game <key>` | 回滚未完成事务 |

退出码：`0` 成功 · `1` 失败 · `2` 用法错误 · `3` 需要人工介入（被阻塞、需 `--allow-overwrite`、有未完成事务）。

## 行为约定

- **受管路径白名单**：mod 里落在白名单外的文件（README、截图等）在导入时被忽略并给出提示；部署阶段出现越界路径直接整单拒绝。
- **冲突**：多个 mod 提供同一路径时，靠后启用的胜出，`plan` 会列出胜者与败者。
- **收编**：目标位置已有内容完全一致的文件时不重复复制，直接记入 manifest（`plan` 会提示）。
- **不删改过的文件**：卸载时如果某文件的磁盘内容与 manifest 记录不符（被用户或其它工具改过），该文件保留并报告，不删除。
- **空目录**：卸载后空目录会保留（无害，不影响游戏）。
- **中文输出**：程序输出 UTF-8；请用 Windows Terminal 或在 `cmd` 里先 `chcp 65001`。

## 测试

```powershell
dotnet test
```

58 个用例，覆盖：路径规范化与越界拦截、顶层目录判定、modinfo 解析、导入（含 zip-slip 拦截）、冲突裁决、外来文件阻塞/备份/还原、**部署→卸载后游戏目录树哈希逐字节复原**、幂等部署、第三方改动保护、崩溃回滚、CLI 端到端与退出码。

## 已知限制（M1）

- 不支持 7z/rar 的**自动化**测试（本机无 7z/rar 打包工具）。读取走 SharpCompress 的 `ArchiveFactory`，zip 已覆盖；7z/rar 需手工验证：
  1. 用任意工具压一个含 `natives/` 的 `.7z`；
  2. `rrm import xxx.7z --game <key>`，确认文件数与 `modinfo.ini` 解析正常。
- 不生成/改写 `.pak`；`pak-mods` 模式的数字前缀排序规则留到 M3 与真游戏一起定。
- 无 profile（M2）、无 `import-fluffy`（M2）、无 GUI（M3）。

## 目录结构

```
src/RRModManager.Core   领域层：路径、压缩包、库、游戏配置、计划、事务、状态
src/RRModManager.Cli    rrm 命令（参数校验 + 排版，不含业务判断）
tests/                  xunit，假游戏目录 + 临时压缩包
docs/                   设计文档与索引
```
