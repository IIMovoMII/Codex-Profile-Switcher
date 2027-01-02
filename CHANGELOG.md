# 更新记录

[最终安装包](https://github.com/IIMovoMII/Codex-Profile-Switcher/releases/tag/v1.0.0-dev) · [源码构建](CONTRIBUTING.md) · [旧版发布页](https://github.com/IIMovoMII/Codex-Profile-Switcher/releases/tag/v0.3.27)

## 1.0.0-dev

这是最后一个 Windows 安装包，以预发布版保留。此后仅提供源码。详见[发布说明](https://github.com/IIMovoMII/Codex-Profile-Switcher/releases/tag/v1.0.0-dev)。

- 重写版使用同一个工作区切换官方账号和 API，尝试导入 v0.3.27 本机档案。
- 切换时整理原生项目和聊天归属，支持经授权的跨服务摘要转换。
- 增加「回到上个连接」和 `recover` 命令。恢复登录和服务设置，保留已经处理的聊天。

## 0.3.27

- API 模式下部分关联 ChatGPT 的项目会隐藏。现在可以在「诊断与维护 → 关联项目对话」直接打开本机对话，或按项目启用 API 本地入口。命令行支持查询、启用和关闭。
- 项目检查优先读取新版 SQLite 桌面状态。切回官方时，仅还原仍在入口中的原对话。新增对话留在本地项目中，原 ChatGPT 关联保留。

[完整公告](https://github.com/IIMovoMII/Codex-Profile-Switcher/releases/tag/v0.3.27) · [适用范围与关闭方法](docs/zh-CN/TROUBLESHOOTING.md#关联项目与-api-本地入口)

## 0.3.26

- 应用内升级沿用安装目录和固定入口，启动向导后关闭切换助手。旧版可从原快捷方式找回入口。
- 首次使用时，根据登录文件是否完整提供导入、官方登录、添加 API 或核对位置的指引。

[查看 0.3.26 发布说明](https://github.com/IIMovoMII/Codex-Profile-Switcher/releases/tag/v0.3.26)

## 0.3.25

- 普通切换从 API 回到官方时，检查可能影响续聊的加密摘要。确认后先备份，再用本机留存的助手答复替代。可见消息保留，部分上下文可能丢失。

[查看 0.3.25 发布说明](https://github.com/IIMovoMII/Codex-Profile-Switcher/releases/tag/v0.3.25) · [转换注意事项](docs/zh-CN/TROUBLESHOOTING.md#切回官方后无法续聊)

## 0.3.24 至 0.3.17

| 版本 | 主要变化 |
| --- | --- |
| [0.3.24](https://github.com/IIMovoMII/Codex-Profile-Switcher/releases/tag/v0.3.24) | 分组显示运行环境和维护工具，精简账号菜单与恢复提示，支持清除无结果的搜索。包含 0.3.22、0.3.23 的变化。 |
| 0.3.23 | 调整诊断页及账号菜单，新增版本提醒红点。 |
| 0.3.22 | 改进 Windows 11 侧栏材质、圆角、选中态和窗口层次。 |
| [0.3.21](https://github.com/IIMovoMII/Codex-Profile-Switcher/releases/tag/v0.3.21) | 修复普通文字误显示手形光标的问题。下列 0.3.17 至 0.3.20 的改动也可在此版本使用。 |
| 0.3.20 | 采用浅灰与白色主题，统一桌面、窗口和安装程序图标。 |
| 0.3.19 | 改进页面布局和操作反馈。账号及记录支持 Ctrl+F，复制记录遵循筛选条件。 |
| 0.3.18 | 保留配置注释和 API 界面偏好，修正代理字段与多行字符串处理，避免无变化写入。 |
| 0.3.17 | 修复预发布版桌面端模型缓存来源校验，恢复正常离开官方账号时的快照更新。 |

## 0.3.16 至 0.3.11

| 版本 | 主要变化 |
| --- | --- |
| [0.3.16](https://github.com/IIMovoMII/Codex-Profile-Switcher/releases/tag/v0.3.16) | 修复路径末尾换行导致入口找不到程序的问题，兼容 BOM、中文路径和旧入口。备份迁移已知启动器，按哈希清理原版旧公告。包含 0.3.15 的修复。 |
| 0.3.15 | 修复子代理继承父会话前缀时的身份误判。保留父段偏移，实际身份冲突时仍停止写入。 |
| [0.3.14](https://github.com/IIMovoMII/Codex-Profile-Switcher/releases/tag/v0.3.14) | 支持原生分页历史，修复 UTF-8 字节索引和 WAL 增量检查，维护游标、轮次和本地分段边界。恢复前核对所有来源。 |
| [0.3.13](https://github.com/IIMovoMII/Codex-Profile-Switcher/releases/tag/v0.3.13) | 恢复 Desktop 版本目录和 `CODEX_CLI_PATH` 查找，兼容 PATH、npm 与自定义目录。识别分页库，未适配的偏移结构会阻止普通切换。 |
| [0.3.12](https://github.com/IIMovoMII/Codex-Profile-Switcher/releases/tag/v0.3.12) | 更新 SQLite 依赖并检查实际加载版本，处理 `GHSA-2m69-gcr7-jv3q`。加强依赖审计，清理旧脚本和界面，修复 CMD 退出码。 |
| [0.3.11](https://github.com/IIMovoMII/Codex-Profile-Switcher/releases/tag/v0.3.11) | 应用内嵌公告、在线公告和仓库版本说明共用来源。包含 0.3.8 至 0.3.10 的变化。 |

[查阅仓库中的历版公告文件](https://github.com/IIMovoMII/Codex-Profile-Switcher/tree/main/docs/zh-CN/releases)

## 0.3.10 至 0.3.1

| 版本 | 主要变化 |
| --- | --- |
| 0.3.10 | 改进安装器压缩，保留完整运行时和简体中文附加资源。 |
| 0.3.9 | 增加 GitHub 限流回退、数据位置恢复和绑定检查。限制已完成备份与更新缓存的留存，保护恢复依赖。 |
| 0.3.8 | 重做 WPF 账号卡片和设置面板，增加操作记录、实际身份核对、筛选与草稿并发保护。 |
| [0.3.7](https://github.com/IIMovoMII/Codex-Profile-Switcher/releases/tag/v0.3.7) | 解决固定入口指向源码目录时无法启动的问题。支持旧入口备份迁移和简体中文安装向导。 |
| 0.3.6 | 按 SHA-256 识别旧 PowerShell 文件，保留用户修改并提供迁移提示。 |
| 0.3.5 | 历史处理支持中断恢复。离开官方账号时保存最新凭据，修复 CLI 连字符参数和后台操作。 |
| 0.3.4 | 官方登录子进程使用隔离工作区，支持取消和身份核验。 |
| 0.3.3 | 官方账号支持独立模型、上下文和代理，编辑设置保留原凭据。 |
| 0.3.2 | 模型列表显示实际路径、来源、更新时间和可用状态。 |
| 0.3.1 | 迁移到 C#、.NET 10 和 WPF，图形版与 CLI 共用账号、模型、历史及恢复逻辑。采用 Windows x64 自包含安装包，修复模态窗口启动问题。 |

## 0.2 系列

| 版本 | 主要变化 |
| --- | --- |
| [0.2.9](https://github.com/IIMovoMII/Codex-Profile-Switcher/releases/tag/v0.2.9) | GitHub API 失败后从正式发布页识别版本并确认两个附件可用。 |
| [0.2.8](https://github.com/IIMovoMII/Codex-Profile-Switcher/releases/tag/v0.2.8) | 修复 Windows Script Host 固定入口的 Unicode 路径解析。 |
| [0.2.7](https://github.com/IIMovoMII/Codex-Profile-Switcher/releases/tag/v0.2.7) | 修复登录状态误判，支持更新重试、直达模型设置和固定入口。 |
| [0.2.6 预览版](https://github.com/IIMovoMII/Codex-Profile-Switcher/releases/tag/v0.2.6) | API 档案支持指定官方快照或手动目录，分开维护两种来源。 |
| [0.2.5 预览版](https://github.com/IIMovoMII/Codex-Profile-Switcher/releases/tag/v0.2.5) | 增加后台更新检查、确认下载和安装包校验，提供当前用户安装器。 |
| 0.2.4 预览版 | 把代理与上下文设置整合到账号编辑中，保留旧档案。 |
