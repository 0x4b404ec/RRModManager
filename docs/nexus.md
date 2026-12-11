# Nexus Mods 集成

在工具里直接搜 mod、取下载、导入并启用。接口是 Nexus Mods v3（`https://api.nexusmods.com/v3`）。

## 先准备 API key

1. 登录 nexusmods.com → 账号设置里的 **API** 页 → 生成个人 API key；
2. `rrm nexus key <api-key>` 保存。

key 只保存在本地：`<数据根>/config/nexus.json`，用 Windows DPAPI（CurrentUser）加密，不落明文，也不会打印到控制台。换机器或换 Windows 用户后解不开，会提示重新设置。清除用 `rrm nexus key --delete`。

搜索**不需要** key（接口允许匿名）；下载、列文件需要。

## 命令

```powershell
rrm nexus status                       # 校验 key 是否有效
rrm nexus search re4 "Ada" [--page 2] [--size 20]
rrm nexus files  re4 <modId>           # 列出该 mod 的文件
rrm nexus versions <fileId>            # 列出文件下的版本
rrm nexus install re4 <modId> [--file <id>] [--no-enable]
```

`<game>` 可以是已注册的游戏 key（`re4`）、预设 id（`re4` / `re4r`），或 Nexus 游戏域名（`residentevil42023`）。域名内置在预设里：

| 预设 | Nexus 域名 |
|---|---|
| `sf6` | `streetfighter6` |
| `tekken8` | `tekken8` |
| `re2` | `residentevil22019` |
| `re3` | `residentevil32020` |
| `re4` | `residentevil42023` |
| `re8` | `residentevilvillage` |
| `re9` | `residentevilrequiem` |

`install` 会下载到 `<数据根>/tmp/nexus/`，导入当前游戏的 mod 库，写回 Nexus 来源（mod id / 文件 id / 版本 id / 版本号），**加入启用集合但不部署**；之后按提示 `plan` 确认再 `deploy`。加 `--no-enable` 则只入库。

## 免费账号与 Premium

下载资格由 Nexus 判定：

- Premium、**开启了直连下载**的文件、官方文件：直接可用。
- 其他情况需要网页给免费用户生成的 `key` + `expires`（在网页的下载链接里），否则 403。用法：

```powershell
rrm nexus install re4 <modId> --download-key <key> --expires <unix 时间戳>
```

没有 key 时的报错会明确提示这一点，不会静默失败。

## 失败语义与限制

| 情况 | 行为 |
|---|---|
| key 无效/过期（401） | 退出 1，提示重新 `rrm nexus key` |
| 无下载资格（403） | 退出 1，提示 Premium / 下载键，并带上服务端 `detail` |
| 触发速率限制（429） | 退出 1，提示稍后重试 |
| 下载文件不是 zip/7z/rar | 拒绝导入，提示手动下载后 `rrm import` |
| 一个 mod 有多个可用文件 | 报错并列出文件 id，用 `--file` 指定 |

- 下载会计入你的 Nexus 账号（请求带 `Application-Name: RRModManager` 与版本号）。
- 不内置、不代发、不缓存分享 mod 内容；下载包导入后即刻从临时区删除。
- 只支持 v3 里"搜 / 列文件 / 列版本 / 取下载链"这几条；合集、收藏、上传、mod 更新检测都还没做。
- API key 是个人凭据：不要提交到仓库，不要贴到日志或截图里。

## 已验证 / 未验证

- 已验证：匿名搜索（真实接口，`tekken8` + 关键词返回 20 条并正确解析作者/分类/域名）；无 key 时 `files`/`install` 返回退出码 3；错误映射与下载/导入/启用链路有单测（stub 响应）。
- 未验证：真实账号的下载资格（需要你的 key，且 Premium 与否行为不同）、免费用户 key/expires 流程。
