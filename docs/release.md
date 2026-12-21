# 发布与更新

## 发布

推 tag 即发布（`.github/workflows/release.yml`）：

```powershell
git tag v0.2.0
git push origin v0.2.0
```

Release 工作流只在 **推 `v*` tag** 时触发：`test → 两次 publish → 打包 → 写校验文件 → 建 Release`。
`main` / PR 不再跑任何 GitHub Actions（2026-12-10 起关闭），提交前请本地执行 `dotnet test` 与 `dotnet build src/RRModManager.App`。

### 更新下载与镜像回退

- 更新先直连 GitHub 资产；连接/等待响应头超过 12 秒，或下载过程中 15 秒没有收到新数据时自动切换镜像（内置 `https://gh-proxy.com/`、`https://ghproxy.net/`，前缀 + 原始 GitHub URL）。
- 校验文件 `SHA256SUMS.txt` 与安装包各自按“最近一次成功来源优先”回退；任一来源成功后继续做 SHA256 校验。
- GitHub API 返回资产 `digest`（`sha256:...`）时会与 `SHA256SUMS.txt` 交叉校验，避免镜像同时篡改包与校验文件。
- 下载使用单次读取无进度超时而不是整包总时长超时，慢速网络不会被 120 秒总超时误杀；API 检查更新单独 30 秒超时。
- 设置页进度行在下载阶段同时显示当前来源/包名；界面停在「校验文件」时通常是在等待直连超时后切镜像。

tag 带 `-test` / `-rc` 等后缀（如 `v0.5.6-test.1`）会发布为 **GitHub prerelease**，不会进入 `/releases/latest`，适合测试版；正式版仍用 `v0.5.6` 这类 tag。

### 资产契约（改名字等于改协议）

| 资产 | 内容 |
|---|---|
| `RRModManager-<ver>-win-x64-selfcontained.zip` | CLI（单文件，自带 .NET 运行时） |
| `RRModManager-<ver>-win-x64-frameworkdependent.zip` | CLI（单文件，需 .NET 8 运行时） |
| `RRModManager-<ver>-win-x64-ui-selfcontained.zip` | **桌面界面**（`RRModManager.exe` + `wwwroot` + .NET 运行时，~60MB） |
| `RRModManager-<ver>-win-x64-ui-frameworkdependent.zip` | 桌面界面（需 .NET 8 **Desktop** 运行时，~1.5MB） |
| `SHA256SUMS.txt` | 每行 `<sha256>  <文件名>`（sha256sum 格式） |

两个 UI 包解压后直接运行 `RRModManager.exe`；数据仍落在 exe 旁边的 `data/`。
GUI 也支持自更新：设置页「更新」检查 → 下载整包 → 逐文件改名替换（`.old`）→ 重启后清理旧文件；失败整体回滚，`data/` 永远不参与替换。

`<ver>` 由 tag 去掉 `v` 得到，必须 `major.minor.patch`。压缩包内只有 `rrm.exe`。

更新器按 `Core/Updates/UpdateAssets.cs` 找资产：包里打进去的 `Distribution`（`selfcontained` / `frameworkdependent`）决定下载哪一个；`SHA256SUMS.txt` 里没有对应条目就拒绝安装。

### 本地复现

```powershell
$v = "0.2.0"
dotnet publish src/RRModManager.Cli -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:Distribution=selfcontained -p:Version=$v -p:DebugType=none -o out/selfcontained
```

## 更新机制

```
rrm update --check   → 查 /releases/latest，比较 semver，有新版本退出码 10
rrm update           → 下载 → SHA256 校验 → 解出 rrm.exe 到 <数据根>/updates/<ver>/
                     → 旧 exe 改名 .old-<时间戳> → 放新 exe → 校验 → 启动新进程
                     → 新进程带 --post-update-cleanup，等旧进程退出后删 .old
rrm update --no-restart → 只替换，下次启动生效
```

环境变量（也给自建/镜像源留口子）：

| 变量 | 默认 | 作用 |
|---|---|---|
| `RRM_UPDATE_REPO` | `0x4b404ec/RRModManager` | Release 所在仓库 |
| `RRM_UPDATE_API` | `https://api.github.com` | API 基址，可指向镜像 |

为什么不是零重启：Windows 不允许覆盖正在运行的 exe，只能改名后放新文件。要做到"改完即生效"得把 Core 抽成可卸载 DLL 或独立 backend 进程，属于架构级重构。

### 失败语义

| 情况 | 行为 |
|---|---|
| 网络失败 / 404 / 所有来源超时 | 报错，退出 1，删除未完成包，不动本地文件 |
| 缺 `SHA256SUMS.txt` 或没有本形态条目 | 拒绝安装（fail-closed），不动本地文件 |
| 下载哈希不匹配 | 删除临时包，拒绝安装 |
| 包内不是恰好一个 `rrm.exe` 或路径非法 | 拒绝安装 |
| 替换时复制/校验失败 | 删除半成品，把 `.old-*` 改回原名，保留旧版本 |
| 自动重启失败 | 打印提示，本次进程正常退出，新版本下次启动生效 |

### 限制

- `Distribution=dev`（本地 `dotnet build`/`dotnet run`）不能自更新：`rrm update` 会拒绝并提示手动下载。
- 通过 `dotnet run` 启动（进程不是 exe）同样拒绝。
- 更新只替换 `rrm.exe`；将来若增加 `wwwroot` 之类的旁路文件，需要扩展资产与解包逻辑。
- 仓库必须是公开的：未认证访问私有仓库的 `releases/latest` 会返回 404。
- 未做代码签名，首次运行可能触发 SmartScreen；后续可加签名与签名校验。

## 手动恢复

更新后启动异常时，把同目录下的 `rrm.exe.old-<时间戳>` 改回 `rrm.exe` 即可回退到旧版本。
