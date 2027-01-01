# 参与贡献

[首页](README.md) · [架构与验证](docs/zh-CN/ARCHITECTURE.md) · [兼容范围](docs/zh-CN/PATH_COMPATIBILITY.md) · [安全说明](SECURITY.md)

## 从问题开始

先搜索[已有问题](https://github.com/IIMovoMII/Codex-Profile-Switcher/issues)。普通缺陷请写明版本、复现步骤、预期和实际结果。涉及安全风险时按[安全说明](SECURITY.md)处理。

| 想改什么 | 建议从哪里开始 |
| --- | --- |
| 首页或使用说明 | 首页只保留定位、下载和第一次切换。具体步骤写在[图形版指南](docs/zh-CN/INSTALL.md)，症状和处理方法写在[故障排查](docs/zh-CN/TROUBLESHOOTING.md)。 |
| 按钮、命令或配置 | 对照界面文字和实际参数，更新对应指南。说明何时生效、是否写入、怎样退出或还原。 |
| 数据适配或修复 | 先用合成数据复现，再检查[职责和事务边界](docs/zh-CN/ARCHITECTURE.md)。新增目录或格式时同步更新查找优先级、显式覆盖及失败行为。 |
| 入口、打包或升级 | 检查静态分发白名单、旧文件迁移和下方的隔离安装要求。 |

## 构建与测试

在 Windows x64 上安装稳定版 .NET 10 SDK。打包另需 Inno Setup 6。以下命令在[源码仓库](https://github.com/IIMovoMII/Codex-Profile-Switcher)根目录的 PowerShell 7 中运行。`global.json` 选择 SDK，`Directory.Packages.props` 集中管理依赖版本。

```powershell
dotnet --version
dotnet restore .\CodexProfileSwitcher.sln --force-evaluate
dotnet build .\CodexProfileSwitcher.sln --no-restore
dotnet test .\CodexProfileSwitcher.sln --no-build
.\tests\test-launcher.ps1
.\tests\test-docs.ps1
```

开发中可先运行与改动有关的测试。请保留直接和传递 NuGet 依赖审计，处理 `NU1901` 至 `NU1904`，保留实际加载原生 SQLite 的版本回归。构建成功后可用 `.\src\Switcher.Cli\bin\Debug\net10.0-windows\Switcher.Cli.exe --help` 查看命令。

### 隔离预览

```powershell
$sdk = (Get-Command dotnet.exe).Source
.\tests\start-frontend-preview.ps1 -DotNetPath $sdk
```

预览脚本使用临时工作区、合成账号、模型目录和模拟 CLI，关闭自动更新检查。检查修改过的交互、取消和失败提示。测试自动定位时，追加 `-AutomaticLocations -AutomaticExecutable`，在「诊断与维护」核对发现的临时程序路径。

请勿让测试访问真实账号、登录 OAuth、切换实际配置或发起真实 API 请求。更新测试模拟 HTTP。公开截图只使用合成数据。请勿提交 `artifacts`、`dist`、用户路径、认证、档案、聊天、运行日志、恢复材料或本机归档。

### 行为回归

- 验证成功、无变化、取消、部分写入失败和下次启动恢复。多文件变更应先核对原状态和持久化恢复材料，发生外部修改时保留现场。
- 路径发现同时测试默认布局、旧版位置、版本目录更新、无效显式路径、权限和占用。未知结构应保留原件，区分缺失、不可读取与未适配。
- 历史和分页变更使用合成 JSONL、SQLite 及 WAL。验证中间字节偏移、父段继承、空表并发插入、未知字段及界面内容，至少覆盖一次通过实际历史服务的完整切换。
- 修改用户文档时检查相对链接、图片和锚点。新增随包文件需列入 `distribution-files.ps1`，仓库专用资料使用完整 GitHub 链接。历史公告的分发规则见下文。

## 打包与隔离安装

在全新检出目录中运行以下命令。构建脚本拒绝覆盖已有的发布目录或同名安装包。

```powershell
.\build-installer.ps1
$version = (Get-Content -Raw -LiteralPath .\version.txt).Trim()
$setup = ".\dist\Codex-Profile-Switcher-Setup-$version.exe"
.\tests\test-docs.ps1 -PublishDirectory ".\artifacts\publish\v$version"
.\tests\test-installer.ps1 -SetupPath $setup
```

重复构建时请同时换用新的 `-OutputDirectory` 和仓库相对的 `-PublishDirectory`，并相应调整验证路径。构建会在发布目录的父目录写 `current-path.txt`。试验包使用独立父目录，保留正式发布指针。可用 `-DotNetPath` 和 `-CompilerPath` 指定工具。

静态文件由白名单选取，运行时来自独立的 `dotnet publish` 输出。WPF 与 CLI 都采用 `win-x64` 自包含发布，保留内置英文和中文附加资源，不裁剪框架，不启用 NativeAOT。`SHA256.json` 对应发布内容，`.exe.sha256` 对应安装器。

**本机只运行具备当前构建隔离凭证的安装测试。** `artifacts/installer-test-proofs` 中的凭证同时绑定安装包和 Inno 源码哈希，不随包发布。测试必须使用临时安装目录、固定入口、账号目录、工作区、独立卸载登记和临时快捷方式。安装、升级、卸载及失败清理均需核对真实桌面和开始菜单入口未变。`/NOICONS` 无法提供这种隔离。无凭证历史安装器只能在可丢弃的虚拟机中运行。

## 提交前

检查 `git diff --check` 和 `git status --short`。提交说明或 PR 请写清用户可见变化、影响的数据、验证步骤及仍未知的风险。分别说明隔离测试、真实账号试用和跨机器验证的范围，未执行项明确标注。

## 维护者发布检查

1. 同步 `version.txt` 与 `Directory.Build.props` 的版本字段。在 `docs/zh-CN/releases/版本号.md` 维护唯一完整公告，更新[变更摘要](CHANGELOG.md)和首页下载链接。普通文档修订无需创建新版本。
2. 确认当前公告与应用内嵌内容一致。安装包只带当前公告，旧公告按原路径留在 GitHub，供旧版本查阅和迁移校验。不要为排版统一改写历史文件。
3. 通过测试、入口验证、打包和隔离安装。正式发布前核对版本标签指向已验证的提交，使用 `gh release create` 的 `--notes-file` 读取同一公告。安装包与校验文件须来自同一次构建。
4. [发布工作流](https://github.com/IIMovoMII/Codex-Profile-Switcher/blob/main/.github/workflows/release-installer.yml)在正式发布事件中核对版本和公告、构建、测试并验收安装器，保留已有同名附件。手动运行工作流只验证构建。发布后复核线上正文、下载地址、附件和校验值。
