<p align="center">
  <img src="docs/assets/icon-512.png" width="128" alt="RRModManager icon" />
</p>

<h1 align="center">RRModManager</h1>

<p align="center">
  RE Engine + Unity/BepInEx 游戏 mod 管理器：松散文件部署、Fluffy 导入、Nexus 接入、REFramework / BepInEx 前置管理。
  <br />
  Windows · .NET 8 · WebView2 + Vue 3
</p>

<p align="center">
  <a href="https://github.com/0x4b404ec/RRModManager/releases/latest"><strong>下载最新版</strong></a>
  ·
  <a href="docs/usage.md">使用文档</a>
  ·
  <a href="docs/verification.md">测试与限制</a>
</p>

## 特点

- **不改写游戏 `.pak`**：只部署松散文件和 `pak_mods`，加载交给 REFramework。
- **SF6 mod 兼容**：部署时把旧 `.tex.143230113` 自动改写为当前 `.tex.241101895`，并按 Fluffy v3.081 重算旧 CMD（`*_cmd*.user.2`）的 RSZ CRC 哈希。
- **部署可撤销**：覆盖前备份原文件，卸载时按 SHA256 精确还原。
- **Fluffy 兼容**：支持 Fluffy 压缩包/目录，按 `modinfo.ini` 拆成合集，`AddonFor` / `Dummymod` 组成二级选项树。
- **Fluffy 游戏目录导入**：直接选择或拖入 `Games/<游戏>` / `Mods`，逐项导入压缩包和文件夹。
- **压缩包懒加载**：导入只记录元数据与文件清单，启用部署时才从 `Mods` 里的压缩包写目标。
- **Mods 自动识别**：直接往 `Games/<game>/Mods` 放压缩包，启动或刷新时自动识别并入库。
- **Nexus 接入**：API key 本地加密；支持搜索、安装、检查更新和 `nxm://` 链接。
- **选项翻译**：启用选项弹窗里可把英文标题/描述译为简体中文，首次使用确认联网；译文本地缓存并默认显示，删除 mod 时自动清理。
- **前置组件**：每个游戏独立下载并安装 REFramework；Unity 游戏通过独立的 BepInEx 运行环境安装 BepInEx 5，插件自动进 `BepInEx/plugins`。
- **现代界面**：明暗主题、无标题栏、小怪兽启动页、拖拽排序、应用内确认框。
- **左栏排序**：游戏与待添加预置图标可拖拽排序，顺序保存在 `data/config/ui.json`。

![启动页](docs/assets/splash-preview-light.png)

## 快速开始

1. 从 [Releases](https://github.com/0x4b404ec/RRModManager/releases/latest) 下载：
   - `RRModManager-<版本>-win-x64-ui-frameworkdependent.zip`（推荐，约 2–3 MB，需要 .NET 8 Desktop Runtime）
   - 或 `ui-selfcontained.zip`（约 74 MB，自带运行时，适合不想装 .NET 的机器）
2. 解压后运行 `RRModManager.exe`。
3. 在「设置 → 支持的游戏」选择游戏目录。
4. 进入「mod 库」：
   - 「导入压缩包」导入单个 mod；
   - 下拉里的「导入 Fluffy 目录」接管整个 Fluffy `Mods`；
   - 打开开关即写入游戏，关闭即移除。

游戏目录里没有 REFramework 时，mod 库顶部会提示并可直接为本游戏安装。

## CLI

```powershell
rrm game add re4 --dir "D:\Steam\steamapps\common\RESIDENT EVIL 4  BIOHAZARD RE4" --preset re4
rrm import "D:\Downloads\HD Alice.zip" --game re4
rrm enable hd-alice --game re4
rrm plan   --game re4
rrm deploy --game re4
rrm purge  --game re4
rrm status --game re4
```

## 数据目录

默认数据放在程序目录下，便携、不写用户目录：

```text
RRModManager.exe
Games/                        玩家可见的 mod 与下载包（与 exe 同级）
  <game>/Mods/                压缩包直接放这里；目录来源使用 <modId>/files/
  <game>/mods.json            该游戏的 mod 元数据索引
data/                         内部状态
  config/                     游戏、UI、Nexus 配置
  state/                      manifest / selection / journal
  backup/<sha256>             被覆盖原文件的内容寻址备份
  prerequisites/<game>/       REFramework / FirstNatives 下载缓存
  tmp/                        导入临时区
```

`data/backup` **不是 mod 备份**：部署覆盖游戏原文件前，按 SHA256 保存一份原文件；同一文件只存一次，卸载时按哈希还原。

## REFramework 与 FirstNatives

- REFramework 按游戏下载，保存到 `data/prerequisites/<game>/`，只安装 `dinput8.dll`（官方要求非 VR 不要解压 `openvr_api.dll` / `openxr_loader.dll`）。
- **SF6 使用 nightly 单体包**：stable `1.5.9.1` 停在 2025-03，SF6 2026-05 的 Ingrid 更新后 stable 会注入失败，必须用 `REFramework-nightly` 的 `REFramework.zip`。其它游戏仍用 stable 分游戏资产。
- 安装后自动把游戏目录 `re2_fw_config.txt` 的 `LooseFileLoader_Enabled` 设为 `true`；`natives` 类 mod 必须开启并**重启游戏**才生效。
- 不做全游戏共享：每个游戏有自己的版本记录。
- FirstNatives 是可选旧插件，安装到 `reframework/plugins/FirstNatives.dll`；SF6 与新版本 REFramework 优先使用自带的 LooseFileLoader。
- 非光追版 RE2/RE3/RE7 需要对应 TDB 资产时，目前请手动下载对应 zip。

## BepInEx（Unity 游戏）

- 适用于 Unity/Mono 游戏，安装 BepInEx 5（当前 5.4.23.6）到游戏根目录。
- 根目录 `Mod.dll`、`plugins/...` 和已经带 `BepInEx/...` 的文件统一映射到 `BepInEx/plugins`；`modinfo.ini`、截图、README 不会进 plugins。
- 更新 BepInEx 只覆盖加载器，保留 `BepInEx/plugins`、`config`、`patchers`；清理也只删加载器，不删用户 mod。
- 手动安装的 BepInEx 会被识别出版本，可继续用应用更新/清理；不接 Thunderstore，但 Thunderstore 的 zip 可以手动导入。

## 支持的游戏

内置预设：`sf6`、`tekken8`、`re2`、`re3`、`re4`、`re8`、`re9`。

REFramework 资产：SF6 用 nightly 单体包；`RE2`、`RE3`、`RE4`、`RE7`、`RE8`、`DMC5`、`MHRISE`、`DD2`、`MHWILDS` 用 stable 分游戏包。没有可用资产映射的游戏会显示提示，不会假装安装成功。

## 第三方

- REFramework（praydog，MIT）— 松散文件 / pak_mods 加载；
- RE_RSZ（alphaZomega，MIT）— SF6 CMD/RSZ 结构 CRC 映射；
- FirstNatives（nfh994 / FluffyQuack fork）— 可选 natives 优先加载插件；
- BepInEx（BepInEx team，LGPL-2.1）— Unity/Mono 插件加载器；
- SharpCompress（MIT）— zip / 7z / rar / tar 读取；
- WebView2（Microsoft）— 桌面界面宿主。

## 文档

- [开发与构建](docs/development.md)
  环境、构建、前端开发、自检命令与目录结构。
- [使用手册](docs/usage.md)
- [桌面界面](docs/ui.md)
- [Nexus Mods 集成](docs/nexus.md)
- [测试与已知限制](docs/verification.md)
- [发布与更新](docs/release.md)
- [设计文档](docs/superpowers/specs/2026-12-09-rrmodmanager-design.md)
