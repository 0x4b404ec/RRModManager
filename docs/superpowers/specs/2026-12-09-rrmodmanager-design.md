# RRModManager 设计（M1）

> 状态：已评审通过，M1 实现中 · 2026-12-09 · 版本 0.1.0

## 一句话

给 RE Engine 系游戏用的 mod 管理器：**staging 库 + 事务化部署 + manifest 记账**，不做 .pak 二进制改写（加载交给 REFramework），把 Fluffy 的"备份即原版、无 profile、更新即失效"三个结构性缺陷正面修掉。

## 背景与取舍

Fluffy Manager 5000（闭源）在 2023 及更早的 RE Engine 上会把 mod 的松散文件写进 `natives\`，再**改写游戏原 `.pak` 使对应条目失效**，迫使引擎回退读松散文件。副作用：游戏一更新 pak 复原，mod 全部失效，且它的"备份"可能备份到别的东西上，卸载回不到原版。

本项目的定位：

- **不碰 `.pak`**：松散文件加载由 REFramework 提供（`LooseFileLoader`），新版游戏用 `pak_mods\` 目录 + 数字前缀。我们只负责把文件放到正确位置并记账。
- **部署可回溯**：每个落到游戏目录的文件都记录 `sha256 + 来源 mod`；卸载只删自己写过且内容未被改动的文件。
- **不静默接管外来文件**：目标路径已有非本工具写入的文件时默认拒绝部署，`--allow-overwrite` 才先备份再覆盖。
- **游戏适配是数据不是代码**：游戏 = 一份 JSON（目录、部署模式、受管路径），新增游戏不改编译产物。

非目标（M1 明确不做）：profile 管理、`import-fluffy` 迁移、GUI、pak 打包/改写、mod 下载。

## 术语

| 术语 | 含义 |
|---|---|
| 数据根（root） | 本工具自己的数据目录，默认程序目录下的 `data/`，可用 `--root` 覆盖；程序目录不可写时直接报错，不退化为用户目录 |
| staging 库 | `<root>/library/<modId>/files/`，存放已解包、已剥掉顶层目录的 mod 文件 |
| 受管路径 | 游戏配置里允许写入的相对路径白名单（可指向目录或单个文件） |
| 目标路径 | 相对游戏目录的路径，统一用 `/` 分隔 |
| 部署 | 把启用集合算出的文件复制进游戏目录，并提交 manifest |
| 卸载（purge） | 按 manifest 删自己写的文件、还原被覆盖的原文件 |

## 架构

```
RRModManager.Core       领域层，无 UI 依赖
├─ Paths/               路径规范化、越界拦截、长路径
├─ Archives/            压缩包读取（zip/7z/rar）与顶层目录判定
├─ Metadata/            modinfo.ini 解析
├─ Library/             staging 库（导入、枚举、元数据）
├─ Games/               游戏定义与注册表（JSON）
├─ Planning/            目标映射、冲突裁决、影响面计划
├─ Deployment/          manifest、backup、journal、执行与回滚
└─ State/               启用集合

RRModManager.Cli        rrm，Core 的第一个消费者
RRModManager.App        （M3）WebView2 瘦宿主 + Vue 前端，不含业务
```

CLI 与未来 GUI 共用同一个门面（`RrmSession`），GUI 通过 WebView2 `postMessage` 做 JSON-RPC，不引入本地端口。

## 数据布局

```
<root>/
  config/games/<gameKey>.json          游戏定义（用户可手改）
  Games/<gameKey>/Mods/                压缩包直接放这里；目录来源为 <modId>/files/
  Games/<gameKey>/mods.json            该游戏的共享元数据索引（含文件清单与 sha256）
  state/<gameKey>/selection.json       启用集合（有序，靠后优先）
  state/<gameKey>/manifest.json        已部署记录 + 被覆盖原文件记录
  state/<gameKey>/journal.jsonl        进行中的事务（存在即代表上次异常中断）
  state/<gameKey>/tx/<txId>/           事务临时区（manifest 前一版本备份）
  backup/<sha256>                      内容寻址的原文件备份
  tmp/                                 导入/复制临时区
```

### manifest

```jsonc
{
  "gameKey": "re4",
  "deployedAt": "2026-12-09T10:00:00+08:00",
  "toolVersion": "0.1.0",
  "entries": {                       // key = 小写目标路径
    "natives/stm/foo.pfb.16": { "path": "natives/STM/foo.pfb.16", "sha256": "…", "size": 1234, "modId": "hd-alice-1a2b3c4d" }
  },
  "overwritten": {                   // 我们覆盖掉的、原本就存在的文件
    "natives/stm/bar.tex.760230703": { "path": "…", "sha256": "…", "backupName": "…" }
  }
}
```

`entries` 是我们拥有的文件（purge 可删）；`overwritten` 是必须还原的原文件。

### journal（事务日志）

逐行追加 JSON（JSONL），每行一个操作，写完 `flush(true)` 才动文件：

```
{"tx": "20261209-…", "op": "begin", "game": "re4", "startedAt": "…"}
{"tx": "…", "op": "backup", "path": "natives/x", "backupName": "…"}
{"tx": "…", "op": "write",  "path": "natives/y", "sha256": "…"}
{"tx": "…", "op": "remove", "path": "natives/z", "backupName": "…"}
{"tx": "…", "op": "restore","path": "natives/w", "backupName": "…"}
{"tx": "…", "op": "manifest-replace", "hadPrevious": true}
```

## 部署算法

1. 读游戏定义、启用集合、现有 manifest；若 `journal.jsonl` 存在 → 拒绝执行，提示先 `rrm recover`。
2. 按启用顺序叠加目标映射：同一目标路径后启用者胜，记录冲突（winner / losers）。
3. 校验每个目标路径落在受管路径内，否则整单拒绝（`OutOfScope`）。
4. 与 manifest、磁盘三方比对，得出：

| 情况 | 动作 |
|---|---|
| manifest 有且 sha 相同 | 跳过 |
| 磁盘有同内容文件、manifest 没有 | **收编**（记入 manifest，不复制），提示 |
| 磁盘有不同内容文件、manifest 没有 | 默认 `Blocked`；`--allow-overwrite` 时先备份再写 |
| 其它 | 写入（`New` / `Update`） |
| manifest 有、本次不需要 | 删除（先备份） |
| `overwritten` 里有、本次不再覆盖 | 还原原文件 |

5. 执行顺序：备份 → 写入 → 删除 → 还原 → 提交 manifest。写入走"临时文件 + Move 覆盖"，写完校验 `sha256`（防杀软静默篡改）。
6. manifest 提交前把旧版本存到 `tx/<txId>/manifest.prev`，并写 `manifest-replace` 日志行；成功后才删除 journal。
7. 任何一步失败都保留 journal，`rrm recover` 按日志逆序回滚并恢复旧 manifest。

## 路径安全

- 统一 `/` 分隔；拒绝绝对路径、盘符、`..`、`.`、空段、Windows 非法字符、控制字符、保留设备名（`CON`/`NUL`/`COM1`…）、段尾空格与句点。
- 拼接后再次校验结果仍在游戏目录 / 数据根之内（双保险）。
- 超过 260 字符走 `\\?\` 前缀，避免长路径失败。
- 解包时对每个 entry 做同样校验，命中即跳过并记警告（zip-slip）。

## 顶层目录判定

按顺序命中即停（都作用于剥掉 `__MACOSX/`、`.DS_Store`、`Thumbs.db` 后的文件集）：

1. 根上有 `modinfo.ini` → 根 = `.`
2. 唯一顶层目录下（深度 1）有 `modinfo.ini` → 根 = 该目录
3. 唯一顶层目录名 == 压缩包/目录名 → 根 = 该目录
4. 唯一顶层目录名属于受管路径根名（如 `natives`、`nativePC`、`reframework`、`pak_mods`、`dinput8.dll`）→ 根 = `.`
5. 唯一顶层目录 → 根 = 该目录（记提示）
6. 其余 → 根 = `.`，标记 `Ambiguous` 并要求 `plan` 显式展示

## CLI 契约（M1）

```
rrm [--root <dir>] [--json] <命令>

rrm game add <key> --dir <游戏目录> [--name <显示名>] [--mode loose|pak-mods|basic] [--managed <相对路径,...>]
rrm game list
rrm import <压缩包|目录> --game <key> [--name <名称>]
rrm list [--game <key>]
rrm enable <modId>|--all
rrm disable <modId>|--all
rrm plan   --game <key> [--allow-overwrite]
rrm deploy --game <key> [--allow-overwrite] [--dry-run]
rrm purge  --game <key>
rrm status --game <key>
rrm recover --game <key>
```

退出码：`0` 成功；`1` 失败；`2` 用法错误；`3` 需要人工介入（被阻塞、需 `--allow-overwrite`、有未完成事务）。

## 测试与验收

- 单测：路径规范化、顶层目录判定、modinfo 解析、计划比对、事务回滚。
- **M1 验收测试**：假游戏目录（含一个"原版文件"和一份无关文件）→ `deploy` → `purge`，整棵目录树哈希必须与部署前**逐字节一致**。
- 其它必测：二次 deploy 为幂等空操作；第三方改动过的已部署文件在 purge 时**不得删除**（移到 trash 并报告）；journal 残留可回滚；受管范围外的 mod 文件被拒绝。
- 7z/rar 的读取依赖 SharpCompress，自动化用例覆盖 zip；7z/rar 记入 README 的手工验证清单（本机无 7z 打包工具，不伪造通过）。

## 里程碑

| 阶段 | 范围 | 验收 |
|---|---|---|
| M1 | Core + CLI：导入、计划、部署、卸载、回滚、状态 | 假目录树哈希一致 |
| M2 | profile、冲突可视化、`doctor`（REFramework/包漂移检查）、`import-fluffy` | 存量 Fluffy 库可迁移 |
| M3 | `RRModManager.App` + Vue 前端、RE4R 真实适配（`natives` / `pak_mods`） | 真机装/卸成功 |

## 已知限制（M1）

- 不生成/改写 `.pak`；`pak_mods` 模式的数字前缀规则留到 M3 与真游戏一起定。
- 无 profile，切换组合靠 `enable/disable`。
- 备份为内容寻址，同一文件多份不重复占用空间；备份不做自动清理（M2 起提供 `rrm gc`）。
