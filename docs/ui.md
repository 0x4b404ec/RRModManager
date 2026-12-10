# 桌面界面（P1）

薄宿主 + WebView2 + Vue。宿主不写任何业务逻辑，界面不碰 manifest。

## 结构

```
src/RRModManager.App/        WinForms 无边框窗口 + WebView2 + 消息转发（无业务）
  WindowChrome.cs            DWM 圆角/深色、四边缩放命中测试、标题栏拖拽
web/                         Vue 3 + Vite + TS + Tailwind 4 + shadcn-vue 约定
  src/components/TitleBar.vue  自绘标题栏（拖拽/双击最大化/最小化/关闭）
  src/components/Rail.vue      最左侧 72px 游戏栏
  src/components/Sidebar.vue   随上下文切换的二级导航
  src/rpc.ts                   RpcClient：WebView2 实现 + 浏览器 Mock
Core/Protocol/               JSON-RPC 分发器与服务注册（可单测）
```

## 窗口

- 没有标题栏：内容顶到窗口边缘，窗口按钮浮在右上角（`WindowControls.vue`）。
- 内容放在一个内缩的圆角面板里（右侧/底部各留约 8px 空隙），页面 header 与正文都在面板内；页面 header 右侧预留 `pr-40` 给浮动按钮。
- 顶部 10px 是隐形拖动带（`data-rrm-drag-strip`）：按下拖动窗口，双击最大化；移动/缩放仍由宿主的 `WS_THICKFRAME` + `WM_NCHITTEST` 负责。
- 标题栏不是必需品，所以当前页面名靠内容区自己的标题（概览 / mod 库 / 部署状态）表达。
- 宿主提供的窗口方法：`window.minimize` / `window.toggleMaximize` / `window.close` / `window.drag` / `window.state`。

## 导航模型

- 最左侧栏：Home + 已注册游戏（首字母色块，选中显示左侧强调条）+ 添加按钮（P2）。
- 二级栏随上下文变：Home 下是「概览 / 游戏 / 设置」，进入游戏后是「mod 库 / 部署状态」。
- 深链接：`#/home/overview`、`#/home/games`、`#/home/settings`、`#/game/<key>/mods`、`#/game/<key>/status`；宿主可用 `--route /game/re4/mods` 直接打开，便于自动化截图与将来的托盘跳转。

## 通道

- 前端 `window.chrome.webview.postMessage({jsonrpc, id, method, params})`；
- 宿主 `WebMessageReceived` → `JsonRpcDispatcher` → `PostWebMessageAsJson(reply)`；
- 没有本地端口、没有 CORS、没有 token；静态资源通过 `SetVirtualHostNameToFolderMapping("app.local", "wwwroot")` 提供，页面地址是 `http://app.local/index.html`。

已注册方法（P1）：`app.info`、`games.list`、`mods.list`、`status.get`、`plan.get`。写操作在 P2 接，会复用 `OperationProgress` 做进度通知。

## 开发

```powershell
cd web
npm install
npm run dev          # 浏览器里用 MockRpc，不启动宿主
npm run build        # 产出 dist/，dotnet build 会自动拷到 wwwroot
```

```powershell
dotnet build src/RRModManager.App
src/RRModManager.App/bin/Debug/net8.0-windows/RRModManager.exe
```

`dotnet build` 会在 `web/node_modules` 存在时自动跑 `npm run build` 并复制到输出目录；不存在只警告，不阻塞后端开发。CI 里先 `npm ci` 再构建。

## 数据与便携

- 数据根与 CLI 相同：默认 `<程序目录>/data`，`--root` / `RRM_ROOT` 可覆盖。
- WebView2 的用户数据（缓存、Cookie）也放在 `<数据根>/webview2`，不写 `%LOCALAPPDATA%`。
- 宿主启动即持有数据目录写锁；此时 CLI 的写命令会返回退出码 3，只读命令照常。

## 自检（无人工点击）

```powershell
RRModManager.exe --self-test --root <临时目录>
```

宿主加载页面，等前端把 `window.__rrmReady` 置为 true（此时 `app.info` 与 `games.list` 已成功返回），结果写入 `<数据根>/ui-self-test.log`，退出码 0/1。本机已验证通过。

## 已知限制

- 窗口是系统标题栏；自定义标题栏/无边框留到后续。
- 只读：还不能在界面里导入/部署/Nexus 下载（P2/P3）。
- 前端没有类型检查脚本（`vue-tsc` 版本与 TS 存在兼容窗口，先靠 `vite build` 兜底）。
- WebView2 运行时缺失时只给错误提示，不自动安装；打包仍只有 CLI 两个资产，GUI 资产在 P4。
