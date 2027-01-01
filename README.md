# Codex 切换助手 · Codex Profile Switcher

在 Windows 上管理多个 Codex 官方账号和 API 连接。切换时沿用同一个本地工作区，账号可以分别设置模型、上下文窗口和系统代理。

[**下载 Windows x64 安装包（v0.3.27）**](https://github.com/IIMovoMII/Codex-Profile-Switcher/releases/download/v0.3.27/Codex-Profile-Switcher-Setup-0.3.27.exe) · [SHA-256 校验文件](https://github.com/IIMovoMII/Codex-Profile-Switcher/releases/download/v0.3.27/Codex-Profile-Switcher-Setup-0.3.27.exe.sha256) · [本版变化](docs/zh-CN/releases/0.3.27.md) · [最新正式版](https://github.com/IIMovoMII/Codex-Profile-Switcher/releases/latest)

支持 **Windows 10 / 11 x64**。安装包自带 .NET 10，默认安装到当前用户目录。请先安装 Codex Desktop 或原生 Codex CLI，切换时需要可用的 `codex.exe`。

## 第一次切换

1. 从开始菜单打开 **Codex 账号切换**，在「诊断与维护 → 检查环境」确认能找到 Codex CLI。
2. 保存工作，完全退出 Codex 桌面端和命令行，保持切换助手打开。
3. 在「账号管理 → 添加账号」选择适合自己的方式。已登录就先点「导入当前账号」。添加其他账号时，选择「登录官方账号」或「添加 API 账号」。只用 API 也可以直接开始。
4. 在目标账号卡片上点「切换」。看到「使用中」后重新打开 Codex。首次官方登录会在空白工作区自动完成初始化。

![账号管理页示例。当前官方账号标有「使用中」，其他官方账号和 API 账号均可从卡片切换。](docs/images/accounts.jpg)

## 切换后哪些内容会变

| 内容 | 切换时的行为 |
| --- | --- |
| 身份和设置 | 更新当前认证和受管配置，保留其他个人偏好。编辑档案后，下次切换或点「重新应用设置」才生效。 |
| 聊天和项目 | 继续使用本机同一个 `CODEX_HOME`。普通切换会检查并按需整理本地记录。不同账号能看到的侧边栏内容可能不同。 |
| 关联 ChatGPT 的项目 | API 模式下可能隐藏。可通过桌面端按标题打开已有本地对话，或为符合条件的项目单独启用本地入口。原有云端关联保留。 |

**共用工作区意味着账号之间不隔离本地聊天。** 项目名和路径来自各自电脑。切换助手不把聊天同步到云端或其他用户的设备。通过 Codex 继续对话前，请确认当前账号、服务商和可发送的上下文。

## 按任务查阅

| 我想… | 从这里开始 |
| --- | --- |
| 安装、升级、导入账号 | [安装与第一次使用](docs/zh-CN/INSTALL.md) |
| 设置模型列表、代理和上下文 | [账号设置](docs/zh-CN/INSTALL.md#账号设置) |
| 找到 API 模式下隐藏的项目 | [关联项目与 API 本地入口](docs/zh-CN/TROUBLESHOOTING.md#关联项目与-api-本地入口) |
| 排查切换失败、聊天缺失或续聊报错 | [故障排查](docs/zh-CN/TROUBLESHOOTING.md) |
| 确认数据放在哪里、哪些备份会清理 | [文件位置与兼容范围](docs/zh-CN/PATH_COMPATIBILITY.md) |
| 用终端切换或维护 | [命令行指南](docs/zh-CN/CLI.md) |

## 反馈与开发

提交[普通缺陷](https://github.com/IIMovoMII/Codex-Profile-Switcher/issues/new?template=bug_report.yml)时，请用虚构账号和目录描述问题。凭据、聊天、数据库和原始日志请留在本机。涉及数据泄露风险时请先阅读[安全说明](SECURITY.md)。

[更新记录](CHANGELOG.md) · [参与贡献](CONTRIBUTING.md) · [架构与验证](docs/zh-CN/ARCHITECTURE.md) · [MIT 许可证](LICENSE.txt) · [第三方声明](THIRD-PARTY-NOTICES.txt)

Codex Profile Switcher is a Windows desktop app and CLI for switching between Codex OAuth accounts and API profiles in one local workspace. The interface and guides are in Simplified Chinese.
