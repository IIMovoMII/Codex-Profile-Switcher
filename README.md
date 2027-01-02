# Codex 账号切换

**日常使用推荐 [Codex++](https://github.com/BigPizzaV3/CodexPlusPlus)。本项目已停止维护安装包，今后仅提供源码。**

这个工具最初想解决一个问题。官方账号和 API 之间切换后，能不能打开原来的项目，接着上次的对话继续工作？

Codex 桌面端的登录方式、项目索引和聊天格式会随版本变化。同一份历史在不同服务上也可能被拒绝。每次分发安装包，都需要重新验证切换、续聊和失败恢复。我们决定把维护范围收回到源码。需要特定功能的开发者，可以按 MIT 许可自行 Fork、修改和构建。

## 已经在用怎么办

- **继续用已有版本**。无需为这次公告升级。请保留原工作区和本机登录备份。准备卸载或换用其他工具时，建议先返回官方账号，确认 Codex 能正常打开。不要同时用两个工具写入同一份配置。
- **查看最后一个安装包**。[1.0.0-dev 发布页](https://github.com/IIMovoMII/Codex-Profile-Switcher/releases/tag/v1.0.0-dev)提供 Windows x64 安装包、SHA-256 和对应源码。这是重写版，保留预发布标识。[使用与恢复指南](https://github.com/IIMovoMII/Codex-Profile-Switcher/blob/main/next/README.md)说明了账号导入、项目归属和「回到上个连接」。
- **继续使用 v0.3.27**。请看[旧版说明](docs/zh-CN/INSTALL.md)和[旧版故障排查](docs/zh-CN/TROUBLESHOOTING.md)。两个版本的入口和命令有差异。

[Codex++](https://github.com/BigPizzaV3/CodexPlusPlus) 是独立项目。请按对方的文档安装和配置，勿直接复制本工具的账号档案。

## 自行构建

重写版代码在 [`next/`](https://github.com/IIMovoMII/Codex-Profile-Switcher/tree/main/next)。准备 Windows x64、.NET 10 SDK 和已运行过的 Microsoft Store 版 Codex，在仓库根目录打开 PowerShell。

```powershell
dotnet build .\next\Switcher.csproj -c Release
.\next\codex-switcher.cmd check
.\next\codex-switcher.cmd demo
```

`check` 和 `demo` 使用隔离工作区。准备使用自己的账号时，打开 `next\CodexProfileSwitcher.vbs`。根目录的启动器和解决方案属于旧版。

**续聊前请核对服务地址。** 所选服务可能收到历史上下文。切换助手会处理本机登录和聊天文件，摘要转换可能损失早期上下文。请先阅读[安全与隐私](SECURITY.md)。

[开发说明](CONTRIBUTING.md) · [版本记录](CHANGELOG.md) · [MIT 许可](LICENSE.txt)
