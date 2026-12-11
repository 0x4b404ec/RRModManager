# 开发与构建

面向修改 RRModManager 源码的开发者。玩家下载与使用请看 [README](../README.md) 和 [使用手册](usage.md)。

## 环境

- Windows 10/11 x64；
- .NET 8 SDK；
- Node.js 20+（前端）；
- WebView2 Runtime（运行桌面版需要）。

## 构建

```powershell
dotnet build
dotnet test
dotnet build src/RRModManager.App -c Release
```

测试包含 Core 与桌面桥；提交前至少跑一次 `dotnet test`。

## 前端

```powershell
cd web
npm install
npm run dev
```

Vite 开发服务器可脱离 WebView2 使用 Mock 数据。桌面版构建时，前端产物会复制到 App 输出目录的 `wwwroot/`。

## 桌面自检

```powershell
RRModManager.exe --self-test --root <临时目录>
RRModManager.exe --self-test-download --root <临时目录>
RRModManager.exe --self-test-job --root <临时目录> --route /game/re4/mods
```

`--self-test` 校验页面桥与首屏；`--self-test-download` 校验下载中心通知；`--self-test-job` 需要已注册对应游戏。

## 目录结构

```text
src/RRModManager.Core    领域层：库、计划、部署、Nexus、前置组件、JSON-RPC
src/RRModManager.Cli     rrm 命令行
src/RRModManager.App     WinForms + WebView2 薄宿主
web/                     Vue 3 + Tailwind 4 + shadcn-vue 约定
tests/                   xunit
docs/                    使用、UI、Nexus、发布、设计文档
tools/                   图标与字标生成脚本
```

## 数据与调试

- 本地调试建议使用 `--root .\local-data`，`local-data/` 已在 `.gitignore` 中；
- 数据默认布局见 [使用手册](usage.md#数据目录)；
- 发布流程见 [发布与更新](release.md)；
- 协作规则与硬性约束见仓库根目录 `AGENTS.md`。
