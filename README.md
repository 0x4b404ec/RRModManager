# RRModManager

RE Engine 系游戏（RE2/3/4 Remake、RE8、DMC5、MH Rise 等）的 mod 管理器。只复制文件并记账，**不改写游戏 `.pak`**；松散文件加载交给 REFramework。当前只有 CLI（`rrm`）。

## 快速开始

```powershell
dotnet build
$rrm = "src/RRModManager.Cli/bin/Debug/net8.0/rrm.exe"

& $rrm game add re4 --dir "D:\Steam\steamapps\common\RESIDENT EVIL 4  BIOHAZARD RE4" --preset re4
& $rrm game presets           # 内置 sf6 / tekken8 / re2 / re3 / re4 / re8 / re9
& $rrm import "D:\Downloads\HD Alice.zip" --game re4
& $rrm enable hd-alice --game re4
& $rrm plan   --game re4      # 先看影响面
& $rrm deploy --game re4
& $rrm purge  --game re4      # 回到原版
```

数据放在程序目录下的 `data/`（便携，不写用户目录），`--root <目录>` 可改；程序目录不可写时会直接报错提示换目录。

## 文档

- [使用手册](docs/usage.md)
  全部命令、参数、退出码，以及冲突、收编、拒绝覆盖等行为约定。
- [Nexus Mods 集成](docs/nexus.md)
  在工具里搜 mod、下载、导入并启用；API key 本地 DPAPI 加密，支持免费账号的下载键。
- [桌面界面](docs/ui.md)
  WebView2 薄宿主 + Vue 3 + Tailwind 4 的分层与开发方式；P1 提供库/游戏/部署状态只读页。
- [测试与已知限制](docs/verification.md)
  怎么跑测试、覆盖了什么、7z/rar 与预设路径的手工验证步骤、M1 的边界。
- [发布与更新](docs/release.md)
  tag 触发 GitHub Release 出两个单文件包 + SHA256SUMS（只在 `v*` tag 跑，其余提交不跑 Actions）。
- [设计文档](docs/superpowers/specs/2026-12-09-rrmodmanager-design.md)
  部署模型（staging + manifest + 事务日志）、路径白名单、顶层目录判定、CLI 契约与验收标准。

## 目录

```
src/RRModManager.Core   领域层：路径、解包、库、游戏配置、计划、事务、状态、Nexus、JSON-RPC
src/RRModManager.Cli    rrm 命令（只做参数校验与排版）
src/RRModManager.App    WebView2 薄宿主（窗口 + 消息转发，无业务）
web/                    Vue 3 + Vite + Tailwind 4 前端
tests/                  xunit，假游戏目录 + 临时压缩包
docs/                   文档
```
