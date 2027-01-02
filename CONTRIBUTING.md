# 从源码运行和修改

仓库仅提供源码，不再发布安装包。需要适配自己的 Codex 版本时，建议先 Fork，保留一份可独立运行的旧构建。许可条款见 [MIT](LICENSE.txt)。

## 选择入口

| 目录 | 用途 |
| --- | --- |
| [next](https://github.com/IIMovoMII/Codex-Profile-Switcher/tree/main/next) | 1.0.0-dev 重写版。WPF 和命令行共用同一套切换逻辑。 |
| `src/`、`CodexProfileSwitcher.sln`、`tests/` | v0.3.27 历史实现及其测试。参见[旧版架构](docs/zh-CN/ARCHITECTURE.md)。 |

## 构建重写版

使用 Windows x64、.NET 10 SDK 和已启动过的 Microsoft Store 版 Codex。保留完整仓库，重写版还使用根目录的依赖版本配置和旧版图标。

```powershell
dotnet build .\next\Switcher.csproj -c Release
.\next\codex-switcher.cmd check
.\next\codex-switcher.cmd demo
```

自检和演示使用临时工作区。演示关闭后，运行 `.\next\CodexProfileSwitcher.vbs` 会进入真实工作区。自用安装包可用 Inno Setup 6 和 `.\build-installer.ps1 -Next` 生成。省略 `-Next` 会构建旧版。没有自动发布流程。

## 按问题定位代码

- 切换、登录核验和恢复连接看 `next/Switch.cs`、`Codex.cs`、`Recovery.cs`。模拟目标不可用时，核对能否回到原账号或 API 并再次切换。
- 配置和旧档案导入看 `Settings.cs`、`Connections.cs`、`Profiles.cs`。确认没有混用服务地址和凭据。
- 项目和聊天看 `ProjectLinks.cs`、`Projects.cs`、`DesktopState.cs`、`Replay.cs`。用合成样本核对原 ID、分页、分支、主动移出与删除。
- 界面看 `MainWindow.xaml` 和 `MainWindow.xaml.cs`。隔离样本及主要自检在 `Sample.cs`。

不要用日常账号做破坏性测试。分享改动前检查[安全与隐私](SECURITY.md)，只提交源码和脱敏样本。改文档后用 PowerShell 7 运行 `.\tests\test-docs.ps1`。
