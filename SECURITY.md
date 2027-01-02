# 安全与隐私

[首页](README.md) · [重写版恢复指南](https://github.com/IIMovoMII/Codex-Profile-Switcher/blob/main/next/README.md) · [旧版数据位置](docs/zh-CN/PATH_COMPATIBILITY.md)

**安装包已停止维护。** 已发布版本不会再收到安装包安全更新。自行构建时请核对依赖和本地改动。

## 报告问题

**公开 Issue 和附件对其他人可见。** 普通故障请使用[缺陷报告](https://github.com/IIMovoMII/Codex-Profile-Switcher/issues/new?template=bug_report.yml)。只需提供软件版本、复现步骤、预期与实际结果。可以用「官方 A」「接口 B」「项目甲」说明对应关系。

如果问题可能泄露凭据、聊天或其他用户的数据，请先查看[仓库安全页](https://github.com/IIMovoMII/Codex-Profile-Switcher/security)。仅在出现 **Report a vulnerability** 时通过该入口私下报告。若没有可用的私密入口，可在公开 Issue 中只请求维护者提供私密联系方式，暂不披露复现细节、样本或受影响的个人信息。

如已误发密钥或令牌，请尽快在对应服务商处撤销或轮换，移除公开内容，并核查相关账号的活动。不要把新凭据写在跟进回复里。

## 分享前检查

- 不上传 `auth.json`、`config.toml`、`profiles.json`、`*.dpapi`、数据库、聊天文件、原始日志、备份或整个数据目录。
- 隐去邮箱、Windows 用户名、账号与请求标识、服务地址、私人路径、项目名称、对话标题和正文。复制记录和 CLI 的 JSON 输出也要检查。
- 优先提供脱敏后的短错误提示。确需截图时只截相关控件，检查窗口标题、侧栏、通知和背景。

## 本机数据的边界

本工具面向同一位 Windows 用户管理自己的多个账号。档案凭据使用当前用户的 Windows DPAPI 保护，解密还依赖原工作区路径。当前登录文件、档案元数据、历史备份和操作记录仍需妥善保管。请勿假设整个数据目录都已加密。

多个档案共用一个 `CODEX_HOME`，本地聊天可能在不同账号下可见。重写版会修改本机项目关联和聊天记录。切换期间，API 密钥可能以明文留在工作区的 `auth.json`。项目名和目录从当前设备读取，安装包不携带使用者的项目。对有隔离要求的工作，请避免让这些账号共用工作区。

## 什么时候会联网

| 操作 | 涉及的服务 |
| --- | --- |
| v0.3.27 启动检查、手动检查或下载更新 | 访问本项目的 GitHub 发布信息、公告与附件。可在「设置与更新」关闭启动检查。 |
| 登录或重新授权官方账号 | 助手调用 Codex 原生登录流程，由用户完成授权。 |
| 切换后的认证检查 | 调用本机 Codex CLI 检查登录状态，不向 API 服务商发送测试对话。 |
| 在 Codex 中继续聊天 | Codex 使用当前账号和接口处理请求。使用第三方 API 前，请核对服务商及允许发送的对话上下文。 |

## 安装来源

[最后一个安装包](https://github.com/IIMovoMII/Codex-Profile-Switcher/releases/tag/v1.0.0-dev)附有 SHA-256 文件。请按[重写版指南](https://github.com/IIMovoMII/Codex-Profile-Switcher/blob/main/next/README.md)核对。哈希匹配不能替代代码签名。勿运行来源不明或校验失败的文件。
