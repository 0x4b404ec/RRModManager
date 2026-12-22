<p align="center">
  <img src="docs/assets/icon-512.png" width="128" alt="RRModManager icon" />
</p>

<h1 align="center">RRModManager</h1>

<p align="center">
  RE Engine + Unity/BepInEx 游戏 mod 管理器：松散文件部署、Fluffy 导入、Nexus 接入、REFramework / BepInEx 前置管理。
  <br />
  Windows · .NET 8 · WebView2 + Vue 3
</p>

## 特点

- **不改写游戏 `.pak`**：只部署松散文件和 `pak_mods`，加载交给 REFramework；游戏原版 PAK 仅只读参考。
- **SF6 兼容**：部署时自动改写旧贴图扩展、修复旧 CMD 的 RSZ CRC，并支持 RSZ 签名迁移、2023 CMD 布局、贴图 mip、swatch 与 mod patch PAK 内部签名迁移。
- **SF6 额外服装槽位**：安装/更新/卸载官方 Slots Loader（固定版本、镜像回退、冲突备份），把选中的单 mod 或合集选项合成为新服装槽位写入 `costume_mods`，支持查看、更新与安全卸载。
- **部署可撤销**：覆盖前备份原文件，卸载时按 SHA256 精确还原。
- **Fluffy 兼容**：支持 Fluffy 压缩包/目录导入，按 `modinfo.ini` 识别合集与二级选项，自动识别 `Games/<game>/Mods` 中的包。
- **压缩包懒加载**：导入只记录元数据与文件清单，安装部署时才从库内压缩包写入目标，节省磁盘与导入时间。
- **Nexus 接入**：API key 本地加密保存，支持搜索、安装与 `nxm://` 链接。
- **选项翻译**：可将英文标题/描述译为简体中文，本地缓存并默认显示，删除 mod 时自动清理。
- **前置组件**：每个游戏独立安装/更新 REFramework（SF6 使用稳定版专用 `SF6.zip`）；Unity 游戏可安装 BepInEx 5 并自动映射插件目录。
- **现代界面**：明暗主题、无标题栏、三栏 MOD 库、合集选项树、拖拽导入与左栏排序、应用内确认框。

## 快速开始

1. 从 [Releases](https://github.com/0x4b404ec/RRModManager/releases/latest) 下载桌面版：
   - `RRModManager-<版本>-win-x64-ui-frameworkdependent.zip`（推荐，约 2–3 MB，需要 .NET 8 Desktop Runtime）
   - 或 `ui-selfcontained.zip`（约 74 MB，自带运行时）
2. 解压后运行 `RRModManager.exe`。
3. 在「设置 → 支持的游戏」选择游戏目录。
4. 进入「MOD库」：
   - 「导入压缩包」导入单个 mod；
   - 下拉里的「导入 Fluffy 目录」接管整个 Fluffy `Mods`；
   - 选中 mod 或合集后，在右侧详情栏底部点击「安装」写入游戏，点击「卸载」移除。

游戏目录缺少 REFramework 时，MOD库顶部会提示并可直接为本游戏安装。

## 第三方

- REFramework（praydog，MIT）— 松散文件 / pak_mods 加载；
- SF6 Slots Loader（Wael3rd/ZZtaii，MIT）— SF6 额外服装槽位加载；
- RE_RSZ（alphaZomega，MIT）— SF6 CMD/RSZ 结构 CRC 映射；
- FirstNatives（nfh994 / FluffyQuack fork）— 可选 natives 优先加载插件；
- BepInEx（BepInEx team，LGPL-2.1）— Unity/Mono 插件加载器；
- SharpCompress（MIT）— zip / 7z / rar / tar 读取；
- WebView2（Microsoft）— 桌面界面宿主。

## 文档

- [文档总入口](docs/README.md)
- [使用手册](docs/usage.md)
- [桌面界面](docs/ui.md)
- [Nexus Mods 集成](docs/nexus.md)
- [SF6 开发文档](docs/sf6-development.md)
- [开发与构建](docs/development.md)
- [测试与已知限制](docs/verification.md)
- [发布与更新](docs/release.md)

## 许可证

MIT License

## 免责声明

本项目为第三方非官方工具，与 Capcom、FromSoftware、Unity、Nexus Mods 及各游戏开发商/发行商无任何关联。

使用本工具修改游戏文件前请自行备份游戏目录与存档；因使用本工具或安装的 mod 导致的游戏损坏、存档丢失、账号处罚或其他损失，由使用者自行承担。

请仅用于你合法拥有的游戏，并遵守相关游戏与平台的服务条款；本工具不提供、不分发任何游戏本体或 mod 资源。
