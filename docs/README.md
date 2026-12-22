# RRModManager 文档

想直接用，从[使用手册](usage.md)开始；想改代码或判断"为什么这样设计"，读[设计文档](superpowers/specs/2026-12-09-rrmodmanager-design.md)。

## 使用

- [使用手册](usage.md)
  全部命令与参数、退出码、冲突/收编/拒绝覆盖等行为约定、数据目录布局。
- [Nexus Mods 集成](nexus.md)
  API key 的保存方式、搜索/下载/安装命令、Premium 与免费下载键的差别、失败语义。
- [桌面界面](ui.md)
  WebView2 薄宿主 + Vue 的分层、JSON-RPC 通道、前端开发与无人工点击的自检方式。
- [SF6 开发文档](sf6-development.md)
  街霸 6 的预设/受管路径、REFramework（稳定版专用 `SF6.zip`）与 LooseFileLoader、贴图扩展与 CMD RSZ CRC 修复算法、PAK 处理、验证与 Fluffy 更新维护流程。
- [RRM 与 Slotsloader Manager 对比](sf6-slotsloader-comparison.md)
  SF6 修复能力清单、只读游戏 PAK/额外服装槽位机制分析、许可边界与已确认的对齐范围。

## 维护

- [开发与构建](development.md)
  环境、构建、前端开发、自测命令、目录结构与调试数据目录。
- [测试与已知限制](verification.md)
  测试怎么跑、352 个用例覆盖了什么、7z/rar 与预设路径的手工验证步骤、M1 边界。
- [发布与更新](release.md)
  tag 发布流程、资产命名契约、`rrm update` 的校验/替换/重启与手动回退。

## 设计

- [2026-12-09 设计（M1）](superpowers/specs/2026-12-09-rrmodmanager-design.md)
  部署模型（staging + manifest + 事务日志）、路径白名单、顶层目录判定、CLI 契约与验收标准。改行为先改这里。
- [2026-12-18 SF6 修复对齐设计](superpowers/specs/2026-12-18-sf6-fixes-alignment.md)
  只读游戏 PAK 拿参考 CMD/proof、RSZ 签名迁移、2023 CMD 布局、mip/swatch 修复与 mod PAK 内部签名迁移设计。
- [2026-12-22 SF6 Slots Loader 集成设计](superpowers/specs/2026-12-22-sf6-slots-loader-integration.md)
  官方 Slots Loader 固定版本安装/更新/冲突备份/安全卸载，额外服装槽位合成、SF6 修复管线、状态展示与 RPC/界面设计。

## 其它

- 仓库根目录 `AGENTS.md`：给协作者/代理的分层、硬性规则与校验命令。
